using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dv3.FileChanger.Core.Text;

/// <summary>
/// A file decoded to text in a way that is guaranteed to round-trip: <see cref="Encode"/> of the unchanged
/// <see cref="Text"/> reproduces the original bytes exactly (same BOM, same encoding, same line endings).
/// </summary>
public sealed class TextDocument
{
    static TextDocument() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private TextDocument(byte[] preamble, Encoding encoding, string text, string label, bool isBinary, long length)
    {
        Preamble = preamble;
        Encoding = encoding;
        Text = text;
        EncodingLabel = label;
        IsBinary = isBinary;
        ByteLength = length;
    }

    /// <summary>The exact BOM bytes found at the start of the file (empty when there was none).</summary>
    public byte[] Preamble { get; }

    /// <summary>Strict encoding (throws on unrepresentable characters) used to write the text back.</summary>
    public Encoding Encoding { get; }

    public string Text { get; }
    public string EncodingLabel { get; }

    /// <summary>The file looked binary and was mapped byte-for-byte (ISO-8859-1) so nothing is lost.</summary>
    public bool IsBinary { get; }

    public long ByteLength { get; }

    public string LineEndings => DescribeLineEndings(Text);

    /// <summary>Encodes <paramref name="text"/> with the original encoding and BOM.</summary>
    /// <exception cref="EncoderFallbackException">A character cannot be represented in the file's encoding.</exception>
    public byte[] Encode(string text)
    {
        var body = Encoding.GetBytes(text);
        if (Preamble.Length == 0) return body;
        var result = new byte[Preamble.Length + body.Length];
        Buffer.BlockCopy(Preamble, 0, result, 0, Preamble.Length);
        Buffer.BlockCopy(body, 0, result, Preamble.Length, body.Length);
        return result;
    }

    public static bool LooksBinary(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF))) return false;
        var sample = bytes[..Math.Min(bytes.Length, 64 * 1024)];
        if (sample.IndexOf((byte)0) < 0) return false;
        return DetectBomlessUtf16(sample) is null;
    }

    /// <summary>Decodes bytes, detecting the encoding unless <paramref name="forcedEncoding"/> is given.</summary>
    public static TextDocument Decode(byte[] bytes, string? forcedEncoding = null)
    {
        if (!string.IsNullOrWhiteSpace(forcedEncoding))
            return DecodeForced(bytes, forcedEncoding);

        // 1. Byte order marks
        foreach (var (bom, factory, label) in Boms)
        {
            if (bytes.AsSpan().StartsWith(bom))
            {
                var enc = factory();
                if (TryRoundTrip(bytes, bom.Length, enc, out var text))
                    return new TextDocument(bom, enc, text, label, false, bytes.Length);
            }
        }

        // 2. UTF-16 without BOM (lots of alternating zero bytes)
        var utf16 = DetectBomlessUtf16(bytes.AsSpan(0, Math.Min(bytes.Length, 64 * 1024)));
        if (utf16 is { } be)
        {
            var enc = new UnicodeEncoding(be, false, true);
            if (TryRoundTrip(bytes, 0, enc, out var text))
                return new TextDocument(Array.Empty<byte>(), enc, text, be ? "UTF-16 BE (no BOM)" : "UTF-16 LE (no BOM)", false, bytes.Length);
        }

        // 3. Binary content: map bytes 1:1 so nothing can be lost
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 64 * 1024)).IndexOf((byte)0) >= 0)
            return Binary(bytes);

        // 4. Valid UTF-8 (this includes plain ASCII)
        var utf8 = new UTF8Encoding(false, true);
        if (TryRoundTrip(bytes, 0, utf8, out var u8))
            return new TextDocument(Array.Empty<byte>(), utf8, u8, IsAscii(bytes) ? "ASCII / UTF-8" : "UTF-8", false, bytes.Length);

        // 5. An encoding declared inside the file (XML declaration, HTML meta charset)
        var declared = DeclaredEncoding(bytes);
        if (declared is not null && TryRoundTrip(bytes, 0, declared, out var dtext))
            return new TextDocument(Array.Empty<byte>(), declared, dtext, Pretty(declared), false, bytes.Length);

        // 6. The system ANSI code page (e.g. Windows-1252)
        try
        {
            var ansi = Strict(Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage));
            if (TryRoundTrip(bytes, 0, ansi, out var atext))
                return new TextDocument(Array.Empty<byte>(), ansi, atext, Pretty(ansi), false, bytes.Length);
        }
        catch (Exception) { /* code page unavailable */ }

        // 7. Last resort: lossless byte mapping
        return Binary(bytes);
    }

    private static TextDocument DecodeForced(byte[] bytes, string name)
    {
        var enc = Strict(ResolveEncoding(name));
        var pre = enc.GetPreamble();
        var bom = pre.Length > 0 && bytes.AsSpan().StartsWith(pre) ? pre : Array.Empty<byte>();
        if (!TryRoundTrip(bytes, bom.Length, enc, out var text))
            throw new InvalidDataException($"The file cannot be read losslessly as {Pretty(enc)}.");
        return new TextDocument(bom, enc, text, Pretty(enc) + (bom.Length > 0 ? " BOM" : string.Empty), false, bytes.Length);
    }

    public static Encoding ResolveEncoding(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        return n switch
        {
            "utf8" or "utf-8" => new UTF8Encoding(false, true),
            "utf16" or "utf-16" or "utf-16le" or "unicode" => new UnicodeEncoding(false, false, true),
            "utf-16be" or "utf16be" => new UnicodeEncoding(true, false, true),
            "utf32" or "utf-32" or "utf-32le" => new UTF32Encoding(false, false, true),
            "utf-32be" => new UTF32Encoding(true, false, true),
            "ansi" => Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage),
            "binary" or "latin1" or "iso-8859-1" => Encoding.Latin1,
            _ when int.TryParse(n, out var cp) => Encoding.GetEncoding(cp),
            _ => Encoding.GetEncoding(name.Trim()),
        };
    }

    private static TextDocument Binary(byte[] bytes)
    {
        var text = Encoding.Latin1.GetString(bytes);
        return new TextDocument(Array.Empty<byte>(), Encoding.Latin1, text, "Binary (byte-exact)", true, bytes.Length);
    }

    private static readonly (byte[] Bom, Func<Encoding> Factory, string Label)[] Boms =
    {
        (new byte[] { 0xEF, 0xBB, 0xBF }, () => new UTF8Encoding(false, true), "UTF-8 BOM"),
        (new byte[] { 0xFF, 0xFE, 0x00, 0x00 }, () => new UTF32Encoding(false, false, true), "UTF-32 LE BOM"),
        (new byte[] { 0x00, 0x00, 0xFE, 0xFF }, () => new UTF32Encoding(true, false, true), "UTF-32 BE BOM"),
        (new byte[] { 0xFF, 0xFE }, () => new UnicodeEncoding(false, false, true), "UTF-16 LE BOM"),
        (new byte[] { 0xFE, 0xFF }, () => new UnicodeEncoding(true, false, true), "UTF-16 BE BOM"),
    };

    private static bool TryRoundTrip(byte[] bytes, int offset, Encoding strict, out string text)
    {
        text = string.Empty;
        try
        {
            text = strict.GetString(bytes, offset, bytes.Length - offset);
            var back = strict.GetBytes(text);
            return back.AsSpan().SequenceEqual(bytes.AsSpan(offset));
        }
        catch (DecoderFallbackException) { return false; }
        catch (EncoderFallbackException) { return false; }
        catch (ArgumentException) { return false; }
    }

    private static Encoding Strict(Encoding e)
    {
        if (e is UTF8Encoding or UnicodeEncoding or UTF32Encoding) return e;
        var clone = (Encoding)e.Clone();
        clone.EncoderFallback = EncoderFallback.ExceptionFallback;
        clone.DecoderFallback = DecoderFallback.ExceptionFallback;
        return clone;
    }

    private static bool? DetectBomlessUtf16(ReadOnlySpan<byte> s)
    {
        if (s.Length < 8 || s.Length % 2 != 0) return null;
        int evenZero = 0, oddZero = 0, pairs = s.Length / 2;
        for (var i = 0; i + 1 < s.Length; i += 2)
        {
            if (s[i] == 0) evenZero++;
            if (s[i + 1] == 0) oddZero++;
        }
        if (oddZero > pairs * 0.4 && evenZero < pairs * 0.05) return false; // LE: high byte zero
        if (evenZero > pairs * 0.4 && oddZero < pairs * 0.05) return true;  // BE
        return null;
    }

    private static readonly Regex DeclRegex = new(
        @"(?:<\?xml[^>]*?encoding\s*=\s*[""']|<meta[^>]+charset\s*=\s*[""']?)(?<n>[A-Za-z0-9_.:\-]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static Encoding? DeclaredEncoding(byte[] bytes)
    {
        var head = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
        var m = DeclRegex.Match(head);
        if (!m.Success) return null;
        try
        {
            var e = Encoding.GetEncoding(m.Groups["n"].Value);
            return e is UTF8Encoding ? null : Strict(e);
        }
        catch (ArgumentException) { return null; }
    }

    private static bool IsAscii(byte[] b)
    {
        foreach (var x in b) if (x > 0x7F) return false;
        return true;
    }

    private static string Pretty(Encoding e) => e.CodePage switch
    {
        1252 => "Windows-1252 (ANSI)",
        28591 => "ISO-8859-1",
        65001 => "UTF-8",
        _ => $"{e.WebName} (CP {e.CodePage})",
    };

    public static string DescribeLineEndings(string text)
    {
        int crlf = 0, lf = 0, cr = 0;
        var limit = Math.Min(text.Length, 4 * 1024 * 1024);
        for (var i = 0; i < limit; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; }
                else cr++;
            }
            else if (c == '\n') lf++;
        }
        var kinds = (crlf > 0 ? 1 : 0) + (lf > 0 ? 1 : 0) + (cr > 0 ? 1 : 0);
        if (kinds == 0) return "No line breaks";
        if (kinds > 1) return "Mixed";
        return crlf > 0 ? "CRLF (Windows)" : lf > 0 ? "LF (Unix)" : "CR (Mac)";
    }
}
