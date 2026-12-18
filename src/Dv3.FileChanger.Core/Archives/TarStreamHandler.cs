using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Dv3.FileChanger.Core.IO;
using SharpCompress.Compressors.BZip2;

namespace Dv3.FileChanger.Core.Archives;

/// <summary>Outer compression of a TAR archive or single compressed file.</summary>
internal enum StreamWrapper { None, GZip, BZip2 }

/// <summary>
/// Native, surgical handling of TAR archives (plain, gzip or bzip2 compressed) and of single gzip / bzip2 files.
/// Only the headers and data of changed entries are rewritten; every other byte of the TAR stream – other entries,
/// PAX/GNU extension headers, padding and the end-of-archive marker – is copied unchanged. The gzip header (file name,
/// modification time, OS, extra fields and comment) is kept as it was.
/// </summary>
internal sealed class TarStreamHandler : IArchiveHandler
{
    private const int Block = 512;

    private readonly string _path;
    private readonly StreamWrapper _wrapper;
    private readonly bool _isTar;
    private readonly FileStream _tar;          // the uncompressed payload (TAR stream or single file)
    private readonly bool _ownsTar;
    private readonly byte[] _gzipHeader = Array.Empty<byte>();
    private readonly CompressionLevel _gzipLevel = CompressionLevel.Optimal;
    private readonly List<TarEntry> _entries = new();

    private sealed record TarEntry(string Path, long HeaderOffset, long DataOffset, long Size, DateTime? Modified, string? Problem);

    /// <summary>Detects whether <paramref name="path"/> is something this handler understands.</summary>
    public static bool CanHandle(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Detect(fs) != null;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static StreamWrapper? Detect(Stream s)
    {
        Span<byte> head = stackalloc byte[Block];
        s.Position = 0;
        var n = s.ReadAtLeast(head, Block, throwOnEndOfStream: false);
        s.Position = 0;
        if (n >= 3 && head[0] == 0x1F && head[1] == 0x8B && head[2] == 8) return StreamWrapper.GZip;
        if (n >= 4 && head[0] == (byte)'B' && head[1] == (byte)'Z' && head[2] == (byte)'h' && head[3] is >= (byte)'1' and <= (byte)'9') return StreamWrapper.BZip2;
        if (n == Block && IsTarHeader(head)) return StreamWrapper.None;
        return null;
    }

    public TarStreamHandler(string path)
    {
        _path = path;
        using (var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            _wrapper = Detect(probe) ?? throw new InvalidDataException("Not a TAR, gzip or bzip2 file.");

        if (_wrapper == StreamWrapper.None)
        {
            _tar = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        }
        else
        {
            _ownsTar = true;
            _tar = TempStream();
            using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            if (_wrapper == StreamWrapper.GZip)
            {
                (_gzipHeader, _gzipLevel) = ReadGzipHeader(src);
                src.Position = 0;
                using (var gz = new GZipStream(src, CompressionMode.Decompress, leaveOpen: true)) gz.CopyTo(_tar);
            }
            else
            {
                using var bz = OpenBZip2(src, CompressionMode.Decompress);
                bz.CopyTo(_tar);
            }
            _tar.Position = 0;
        }

        Span<byte> first = stackalloc byte[Block];
        _isTar = _tar.Length >= Block && _tar.ReadAtLeast(first, Block, false) == Block && IsTarHeader(first);
        _tar.Position = 0;

        var baseName = Path.GetFileName(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (_isTar)
        {
            Format = _wrapper switch { StreamWrapper.GZip => "TAR.GZ", StreamWrapper.BZip2 => "TAR.BZ2", _ => "TAR" };
            ParseTar();
        }
        else
        {
            Format = _wrapper == StreamWrapper.GZip ? "GZ" : "BZ2";
            var name = _wrapper == StreamWrapper.GZip ? GzipFileName(_gzipHeader) : null;
            if (string.IsNullOrEmpty(name))
                name = ext is ".gz" or ".bz2" or ".gzip" ? Path.GetFileNameWithoutExtension(baseName) : baseName;
            DateTime? modified = null;
            if (_wrapper == StreamWrapper.GZip && _gzipHeader.Length >= 8)
            {
                var t = BinaryPrimitives.ReadUInt32LittleEndian(_gzipHeader.AsSpan(4));
                if (t != 0) modified = DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime;
            }
            modified ??= File.GetLastWriteTime(path);
            _entries.Add(new TarEntry(ArchiveHandlers.NormalizeEntry(name), 0, 0, _tar.Length, modified, null));
        }

        Entries = _entries.Select(e => new ArchiveEntryInfo(e.Path, e.Size, true, e.Problem, e.Modified)).ToList();
    }

    public string Format { get; }
    public bool CanWrite => true;
    public string? WriteUnavailableReason => null;
    public IReadOnlyList<ArchiveEntryInfo> Entries { get; }

    // ============================================================================================
    // Reading
    // ============================================================================================

    public void ReadEntries(ISet<string> paths, Action<ArchiveEntryInfo, byte[]> onEntry, CancellationToken ct)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var e = _entries[i];
            if (!paths.Contains(e.Path)) continue;
            if (e.Size > int.MaxValue) continue;
            var buf = new byte[e.Size];
            _tar.Position = e.DataOffset;
            _tar.ReadExactly(buf);
            onEntry(Entries[i], buf);
        }
    }

    private void ParseTar()
    {
        var header = new byte[Block];
        string? longName = null;
        Dictionary<string, string>? pax = null;
        long pos = 0;
        while (pos + Block <= _tar.Length)
        {
            _tar.Position = pos;
            _tar.ReadExactly(header);
            if (header.All(b => b == 0)) break;                      // end-of-archive marker
            if (!IsTarHeader(header)) throw new InvalidDataException($"Damaged TAR header at offset {pos}.");

            var size = ReadNumber(header.AsSpan(124, 12));
            var type = (char)header[156];
            var dataOffset = pos + Block;
            var next = dataOffset + RoundUp(size);

            switch (type)
            {
                case 'L':                                             // GNU long name for the next entry
                    longName = ReadNulString(ReadBytes(dataOffset, size));
                    break;
                case 'x':                                             // PAX header for the next entry
                    pax = ParsePax(ReadBytes(dataOffset, size));
                    break;
                case 'K': case 'g':                                   // long link name / global PAX – not needed
                    break;
                default:
                    var name = pax?.GetValueOrDefault("path") ?? longName ?? UstarName(header);
                    if (pax?.TryGetValue("size", out var paxSize) == true && long.TryParse(paxSize, out var ps))
                    {
                        size = ps;
                        next = dataOffset + RoundUp(size);
                    }
                    if (type is '0' or '\0' or '7')
                    {
                        var mtime = ReadNumber(header.AsSpan(136, 12));
                        DateTime? modified = mtime > 0 ? DateTimeOffset.FromUnixTimeSeconds(mtime).LocalDateTime : null;
                        var problem = pax?.ContainsKey("size") == true
                            ? "size is stored in a PAX header (files over 8 GB) – read only"
                            : null;
                        _entries.Add(new TarEntry(ArchiveHandlers.NormalizeEntry(name), pos, dataOffset, size, modified, problem));
                    }
                    longName = null;
                    pax = null;
                    break;
            }
            pos = next;
        }
    }

    private byte[] ReadBytes(long offset, long size)
    {
        if (size is < 0 or > 16 << 20) throw new InvalidDataException("Implausible TAR extension header size.");
        var buf = new byte[size];
        _tar.Position = offset;
        _tar.ReadExactly(buf);
        return buf;
    }

    // ============================================================================================
    // Writing
    // ============================================================================================

    public void Commit(string archivePath, IReadOnlyDictionary<string, byte[]> changes, bool preserveTimestamps, CancellationToken ct)
    {
        if (changes.Count == 0) return;
        foreach (var key in changes.Keys)
        {
            var e = _entries.FirstOrDefault(x => x.Path == key) ?? throw new InvalidOperationException($"Entry '{key}' not found.");
            if (e.Problem is not null) throw new NotSupportedException($"'{key}' cannot be rewritten: {e.Problem}.");
        }

        using var payload = TempStream();
        if (_isTar) WriteTar(payload, changes, preserveTimestamps, ct);
        else payload.Write(changes.Values.Single());
        payload.Position = 0;

        var temp = archivePath + ".dv3tmp";
        try
        {
            using (var outFs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                switch (_wrapper)
                {
                    case StreamWrapper.None:
                        payload.CopyTo(outFs);
                        break;
                    case StreamWrapper.GZip:
                        WriteGzip(outFs, payload, preserveTimestamps);
                        break;
                    case StreamWrapper.BZip2:
                        using (var bz = OpenBZip2(outFs, CompressionMode.Compress)) payload.CopyTo(bz);
                        break;
                }
            }
            if (_ownsTar is false) _tar.Dispose();                  // release the source before overwriting it
            SafeFile.OverwriteInPlaceFrom(archivePath, temp, preserveTimestamps);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private void WriteTar(Stream output, IReadOnlyDictionary<string, byte[]> changes, bool preserveTimestamps, CancellationToken ct)
    {
        long pos = 0;
        var header = new byte[Block];
        foreach (var e in _entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!changes.TryGetValue(e.Path, out var data)) continue;

            CopyRange(pos, e.HeaderOffset, output);                  // everything before this entry, unchanged
            _tar.Position = e.HeaderOffset;
            _tar.ReadExactly(header);
            WriteNumber(header.AsSpan(124, 12), data.LongLength);
            if (!preserveTimestamps) WriteNumber(header.AsSpan(136, 12), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            WriteChecksum(header);
            output.Write(header);
            output.Write(data);
            var pad = (int)(RoundUp(data.LongLength) - data.LongLength);
            if (pad > 0) output.Write(new byte[pad]);
            pos = e.DataOffset + RoundUp(e.Size);
        }
        CopyRange(pos, _tar.Length, output);                         // remaining entries and end-of-archive blocks
    }

    private void CopyRange(long from, long to, Stream output)
    {
        _tar.Position = from;
        var buf = new byte[1 << 16];
        var left = to - from;
        while (left > 0)
        {
            var n = _tar.Read(buf, 0, (int)Math.Min(buf.Length, left));
            if (n <= 0) throw new EndOfStreamException();
            output.Write(buf, 0, n);
            left -= n;
        }
    }

    private void WriteGzip(Stream output, Stream payload, bool preserveTimestamps)
    {
        var header = (byte[])_gzipHeader.Clone();
        if (!preserveTimestamps && BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) != 0)
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if ((header[3] & 0x02) != 0)                                  // FHCRC: CRC16 of the header
        {
            var crc = Crc32.Compute(header.AsSpan(0, header.Length - 2));
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(header.Length - 2), (ushort)crc);
        }
        output.Write(header);

        uint crc32 = 0;
        long length = 0;
        using (var deflate = new DeflateStream(output, _gzipLevel, leaveOpen: true))
        {
            var buf = new byte[1 << 16];
            int n;
            while ((n = payload.Read(buf, 0, buf.Length)) > 0)
            {
                crc32 = Crc32.Append(crc32, buf.AsSpan(0, n));
                length += n;
                deflate.Write(buf, 0, n);
            }
        }
        Span<byte> trailer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(trailer, crc32);
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[4..], (uint)length);
        output.Write(trailer);
    }

    // ============================================================================================
    // Format helpers
    // ============================================================================================

    private static FileStream TempStream()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Dv3FileChanger");
        Directory.CreateDirectory(dir);
        return new FileStream(Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp"), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
    }

    private static Stream OpenBZip2(Stream s, CompressionMode mode) =>
        BZip2Stream.Create(s, mode == CompressionMode.Compress ? SharpCompress.Compressors.CompressionMode.Compress : SharpCompress.Compressors.CompressionMode.Decompress, decompressConcatenated: true, leaveOpen: true);

    private static long RoundUp(long size) => (size + Block - 1) / Block * Block;

    internal static bool IsTarHeader(ReadOnlySpan<byte> h)
    {
        if (h.Length < Block) return false;
        var stored = ReadNumber(h.Slice(148, 8));
        if (stored <= 0) return false;
        long unsigned = 0;
        for (var i = 0; i < Block; i++) unsigned += i is >= 148 and < 156 ? (byte)' ' : h[i];
        if (unsigned == stored) return true;
        long signed = 0;                                              // some old tars used signed char sums
        for (var i = 0; i < Block; i++) signed += i is >= 148 and < 156 ? (sbyte)' ' : (sbyte)h[i];
        return signed == stored;
    }

    private static void WriteChecksum(byte[] h)
    {
        for (var i = 148; i < 156; i++) h[i] = (byte)' ';
        long sum = 0;
        foreach (var b in h) sum += b;
        var text = Convert.ToString(sum, 8).PadLeft(6, '0');
        Encoding.ASCII.GetBytes(text, h.AsSpan(148, 6));
        h[154] = 0;
        h[155] = (byte)' ';
    }

    /// <summary>Reads an octal (optionally space/NUL padded) or base-256 numeric field.</summary>
    internal static long ReadNumber(ReadOnlySpan<byte> field)
    {
        if (field.Length > 0 && (field[0] & 0x80) != 0)
        {
            long v = field[0] & 0x7F;
            for (var i = 1; i < field.Length; i++) v = (v << 8) | field[i];
            return v;
        }
        long r = 0;
        var any = false;
        foreach (var b in field)
        {
            if (b is (byte)' ' or 0) { if (any) break; continue; }
            if (b is < (byte)'0' or > (byte)'7') return -1;
            r = r * 8 + (b - '0');
            any = true;
        }
        return any ? r : 0;
    }

    /// <summary>Writes a number in the style the field already uses (octal with terminator, or base-256 when too large).</summary>
    internal static void WriteNumber(Span<byte> field, long value)
    {
        var terminated = field[^1] is 0 or (byte)' ';
        var width = terminated ? field.Length - 1 : field.Length;
        var oct = Convert.ToString(value, 8);
        if (oct.Length <= width && (field[0] & 0x80) == 0)
        {
            Encoding.ASCII.GetBytes(oct.PadLeft(width, '0'), field[..width]);
            return;
        }
        field.Clear();
        for (var i = field.Length - 1; i > 0; i--) { field[i] = (byte)(value & 0xFF); value >>= 8; }
        field[0] = 0x80;
    }

    private static string UstarName(ReadOnlySpan<byte> h)
    {
        var name = ReadNulString(h.Slice(0, 100));
        var isPosix = h.Slice(257, 6).SequenceEqual("ustar\0"u8);
        if (isPosix)
        {
            var prefix = ReadNulString(h.Slice(345, 155));
            if (prefix.Length > 0) name = prefix + "/" + name;
        }
        return name;
    }

    private static string ReadNulString(ReadOnlySpan<byte> b)
    {
        var end = b.IndexOf((byte)0);
        if (end >= 0) b = b[..end];
        try { return new UTF8Encoding(false, true).GetString(b); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(b); }
    }

    private static Dictionary<string, string> ParsePax(byte[] data)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var pos = 0;
        while (pos < data.Length)
        {
            var space = Array.IndexOf(data, (byte)' ', pos);
            if (space < 0) break;
            if (!int.TryParse(Encoding.ASCII.GetString(data, pos, space - pos), out var len) || len <= 0 || pos + len > data.Length) break;
            var record = Encoding.UTF8.GetString(data, space + 1, pos + len - space - 2);   // without trailing \n
            var eq = record.IndexOf('=');
            if (eq > 0) result[record[..eq]] = record[(eq + 1)..];
            pos += len;
        }
        return result;
    }

    private static (byte[] Header, CompressionLevel Level) ReadGzipHeader(Stream s)
    {
        var ms = new MemoryStream();
        int Next()
        {
            var b = s.ReadByte();
            if (b < 0) throw new InvalidDataException("Truncated gzip header.");
            ms.WriteByte((byte)b);
            return b;
        }
        for (var i = 0; i < 10; i++) Next();
        var h = ms.GetBuffer();
        var flags = h[3];
        var xfl = h[8];
        if ((flags & 0x04) != 0) { var xlen = Next() | (Next() << 8); for (var i = 0; i < xlen; i++) Next(); }
        if ((flags & 0x08) != 0) while (Next() != 0) { }
        if ((flags & 0x10) != 0) while (Next() != 0) { }
        if ((flags & 0x02) != 0) { Next(); Next(); }
        var level = xfl switch { 2 => CompressionLevel.SmallestSize, 4 => CompressionLevel.Fastest, _ => CompressionLevel.Optimal };
        return (ms.ToArray(), level);
    }

    private static string? GzipFileName(byte[] header)
    {
        if (header.Length < 10 || (header[3] & 0x08) == 0) return null;
        var pos = 10;
        if ((header[3] & 0x04) != 0) pos += 2 + (header[10] | (header[11] << 8));
        var end = Array.IndexOf(header, (byte)0, pos);
        if (end < 0) return null;
        var name = Encoding.Latin1.GetString(header, pos, end - pos);
        return Path.GetFileName(name.Replace('\\', '/').Split('/').Last());
    }

    public void Dispose()
    {
        _tar.Dispose();
    }
}
