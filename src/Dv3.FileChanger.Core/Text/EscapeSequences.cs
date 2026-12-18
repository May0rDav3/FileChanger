using System.Globalization;
using System.Text;

namespace Dv3.FileChanger.Core.Text;

/// <summary>
/// Extended-mode escape sequences (compatible with the well-known editor conventions):
/// \n \r \t \0 \\ \a \f \v \e, \xHH, \uHHHH, \oNNN (octal), \dNNN (decimal), \bNNNNNNNN (binary).
/// </summary>
public static class EscapeSequences
{
    public static readonly string Help =
        @"\n LF   \r CR   \t Tab   \0 NUL   \\ backslash   \a \f \v \e" + "\n" +
        @"\xHH hex   \uHHHH unicode   \oNNN octal   \dNNN decimal   \bNNNNNNNN binary";

    /// <summary>Turns escape sequences into the characters they represent.</summary>
    /// <exception cref="FormatException">A sequence is malformed.</exception>
    public static string Unescape(string input)
    {
        if (input.IndexOf('\\') < 0) return input;
        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c != '\\' || i == input.Length - 1)
            {
                sb.Append(c);
                continue;
            }

            var n = input[++i];
            switch (n)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case '0': sb.Append('\0'); break;
                case 'a': sb.Append('\a'); break;
                case 'f': sb.Append('\f'); break;
                case 'v': sb.Append('\v'); break;
                case 'e': sb.Append('\u001B'); break;
                case '\\': sb.Append('\\'); break;
                case 'x': sb.Append((char)Number(input, ref i, 2, 16, "\\x")); break;
                case 'u': sb.Append((char)Number(input, ref i, 4, 16, "\\u")); break;
                case 'o': sb.Append((char)Number(input, ref i, 3, 8, "\\o")); break;
                case 'd': sb.Append((char)Number(input, ref i, 3, 10, "\\d")); break;
                case 'b': sb.Append((char)Number(input, ref i, 8, 2, "\\b")); break;
                default:
                    // Unknown sequence: keep it exactly as typed.
                    sb.Append('\\').Append(n);
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Only the common character escapes, used for regex replacements (where $ has its own meaning).</summary>
    public static string UnescapeSimple(string input)
    {
        if (input.IndexOf('\\') < 0) return input;
        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c == '\\' && i + 1 < input.Length)
            {
                var n = input[i + 1];
                var mapped = n switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', '\\' => '\\', _ => (char?)null };
                if (mapped is { } m) { sb.Append(m); i++; continue; }
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Makes control characters visible for display (\r, \n, \t, \xHH).</summary>
    public static string Visualize(string s, int max = 200)
    {
        var sb = new StringBuilder(Math.Min(s.Length, max) + 8);
        foreach (var c in s)
        {
            if (sb.Length >= max) { sb.Append('…'); break; }
            switch (c)
            {
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                default:
                    if (char.IsControl(c)) sb.Append("\\x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    private static int Number(string s, ref int i, int digits, int radix, string name)
    {
        if (s.Length - 1 - i < digits)
            throw new FormatException($"{name} needs {digits} digits.");
        var token = s.Substring(i + 1, digits);
        int value;
        try { value = Convert.ToInt32(token, radix); }
        catch (Exception) { throw new FormatException($"'{name}{token}' is not a valid escape sequence."); }
        if (value > 0xFFFF) throw new FormatException($"'{name}{token}' is out of range.");
        i += digits;
        return value;
    }
}
