using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Dv3.FileChanger.Core.Archives;

/// <summary>One entry of a ZIP central directory.</summary>
public sealed class ZipEntryRecord
{
    public required int Index { get; init; }
    public required string Name { get; init; }
    public required ushort Flags { get; init; }
    public required ushort Method { get; init; }
    public required ushort DosTime { get; init; }
    public required ushort DosDate { get; init; }
    public required uint Crc { get; init; }
    public required long CompressedSize { get; init; }
    public required long UncompressedSize { get; init; }
    public required long LocalHeaderActual { get; init; }
    internal byte[] CentralRaw { get; init; } = Array.Empty<byte>();
    internal int Z64UncompressedPos { get; init; } = -1;
    internal int Z64CompressedPos { get; init; } = -1;
    internal int Z64OffsetPos { get; init; } = -1;

    public bool IsDirectory => Name.EndsWith('/') || Name.EndsWith('\\');
    public bool IsEncrypted => (Flags & 0x0001) != 0;
    public bool IsSupportedMethod => Method is 0 or 8;

    public DateTime LastModified
    {
        get
        {
            try
            {
                return new DateTime(((DosDate >> 9) & 0x7F) + 1980, Math.Max(1, (DosDate >> 5) & 0x0F), Math.Max(1, DosDate & 0x1F),
                    (DosTime >> 11) & 0x1F, (DosTime >> 5) & 0x3F, (DosTime & 0x1F) * 2);
            }
            catch (ArgumentOutOfRangeException) { return DateTime.MinValue; }
        }
    }
}

/// <summary>
/// A ZIP reader/writer that changes archives surgically. When entries are replaced, every other byte of the archive is
/// copied verbatim: untouched entries keep their exact compressed data, local headers, extra fields, data descriptors and
/// order; the central directory records are patched in place (CRC, sizes, offsets) so comments, attributes, "version made by"
/// and extra fields survive; the archive comment and any prefix (self-extractor stub) or trailing data are kept.
/// This is the same as extracting a file, editing it and dragging it back into the archive – only less invasive.
/// </summary>
public sealed class SurgicalZip : IDisposable
{
    private const uint LocalSig = 0x04034b50, CentralSig = 0x02014b50, EocdSig = 0x06054b50, Z64EocdSig = 0x06064b50, Z64LocatorSig = 0x07064b50;

    static SurgicalZip() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private readonly FileStream _fs;
    private long _eocdPos, _cdActualStart, _shift, _z64EocdPos = -1, _z64LocatorPos = -1;
    private readonly List<ZipEntryRecord> _entries = new();

    private SurgicalZip(string path)
    {
        Path = path;
        _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        Parse();
    }

    public string Path { get; }
    public IReadOnlyList<ZipEntryRecord> Entries => _entries;

    public static SurgicalZip Open(string path) => new(path);

    /// <summary>Quick check for a ZIP signature (local header or empty-archive EOCD).</summary>
    public static bool IsZipFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> b = stackalloc byte[4];
            if (fs.Read(b) < 4) return false;
            var sig = BinaryPrimitives.ReadUInt32LittleEndian(b);
            if (sig is LocalSig or EocdSig) return true;
            // Self-extracting / prefixed archives: look for the end record.
            return fs.Length >= 22 && FindEocd(fs) >= 0;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public void Dispose() => _fs.Dispose();

    // ------------------------------------------------------------------------------------------------
    // Parsing
    // ------------------------------------------------------------------------------------------------

    private static long FindEocd(FileStream fs)
    {
        var len = fs.Length;
        var scan = (int)Math.Min(len, 22 + 65535 + 1024);
        var buf = new byte[scan];
        fs.Position = len - scan;
        fs.ReadExactly(buf);
        long fallback = -1;
        for (var i = scan - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i)) != EocdSig) continue;
            var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(i + 20));
            var pos = len - scan + i;
            if (pos + 22 + commentLen == len) return pos;
            if (fallback < 0) fallback = pos;
        }
        return fallback;
    }

    private void Parse()
    {
        if (_fs.Length < 22) throw new InvalidDataException("Not a ZIP archive (file too small).");
        _eocdPos = FindEocd(_fs);
        if (_eocdPos < 0) throw new InvalidDataException("Not a ZIP archive (no end of central directory record).");

        var eocd = ReadAt(_eocdPos, 22);
        var diskNo = BinaryPrimitives.ReadUInt16LittleEndian(eocd.AsSpan(4));
        var cdDisk = BinaryPrimitives.ReadUInt16LittleEndian(eocd.AsSpan(6));
        long total = BinaryPrimitives.ReadUInt16LittleEndian(eocd.AsSpan(10));
        long cdSize = BinaryPrimitives.ReadUInt32LittleEndian(eocd.AsSpan(12));
        long cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(eocd.AsSpan(16));

        var isZip64 = false;
        if (_eocdPos >= 20)
        {
            var loc = ReadAt(_eocdPos - 20, 20);
            if (BinaryPrimitives.ReadUInt32LittleEndian(loc) == Z64LocatorSig)
            {
                _z64LocatorPos = _eocdPos - 20;
                var storedZ64 = (long)BinaryPrimitives.ReadUInt64LittleEndian(loc.AsSpan(8));
                _z64EocdPos = LocateZip64Eocd(storedZ64);
                if (_z64EocdPos >= 0)
                {
                    var z = ReadAt(_z64EocdPos, 56);
                    total = (long)BinaryPrimitives.ReadUInt64LittleEndian(z.AsSpan(32));
                    cdSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(z.AsSpan(40));
                    cdOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(z.AsSpan(48));
                    isZip64 = true;
                }
            }
        }

        if (!isZip64 && (diskNo != 0 || cdDisk != 0)) throw new NotSupportedException("Multi-volume (spanned) ZIP archives are not supported.");

        var cdEnd = isZip64 ? _z64EocdPos : _eocdPos;
        _cdActualStart = cdEnd - cdSize;
        _shift = _cdActualStart - cdOffset;
        if (_cdActualStart < 0) throw new InvalidDataException("Corrupt ZIP archive (central directory out of range).");

        var cd = ReadAt(_cdActualStart, (int)cdSize);
        var p = 0;
        for (var i = 0; i < total && p + 46 <= cd.Length; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(p)) != CentralSig)
                throw new InvalidDataException($"Corrupt ZIP central directory at entry {i + 1}.");
            var s = cd.AsSpan(p);
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(s[8..]);
            var method = BinaryPrimitives.ReadUInt16LittleEndian(s[10..]);
            var time = BinaryPrimitives.ReadUInt16LittleEndian(s[12..]);
            var date = BinaryPrimitives.ReadUInt16LittleEndian(s[14..]);
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(s[16..]);
            long comp = BinaryPrimitives.ReadUInt32LittleEndian(s[20..]);
            long uncomp = BinaryPrimitives.ReadUInt32LittleEndian(s[24..]);
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(s[28..]);
            var extraLen = BinaryPrimitives.ReadUInt16LittleEndian(s[30..]);
            var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(s[32..]);
            var diskStart = BinaryPrimitives.ReadUInt16LittleEndian(s[34..]);
            long offset = BinaryPrimitives.ReadUInt32LittleEndian(s[42..]);
            var recLen = 46 + nameLen + extraLen + commentLen;
            var raw = cd.AsSpan(p, recLen).ToArray();

            var nameBytes = raw.AsSpan(46, nameLen);
            var name = ((flags & 0x0800) != 0 ? Encoding.UTF8 : Encoding.GetEncoding(437)).GetString(nameBytes);

            int zU = -1, zC = -1, zO = -1;
            var e = 46 + nameLen;
            var eEnd = e + extraLen;
            while (e + 4 <= eEnd)
            {
                var id = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(e));
                var size = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(e + 2));
                if (id == 0x0001)
                {
                    var f = e + 4;
                    if (uncomp == 0xFFFFFFFF && f + 8 <= e + 4 + size) { zU = f; uncomp = (long)BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(f)); f += 8; }
                    if (comp == 0xFFFFFFFF && f + 8 <= e + 4 + size) { zC = f; comp = (long)BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(f)); f += 8; }
                    if (offset == 0xFFFFFFFF && f + 8 <= e + 4 + size) { zO = f; offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(f)); f += 8; }
                    if (diskStart == 0xFFFF) { /* disk number follows: ignored */ }
                }
                e += 4 + size;
            }

            _entries.Add(new ZipEntryRecord
            {
                Index = i,
                Name = name,
                Flags = flags,
                Method = method,
                DosTime = time,
                DosDate = date,
                Crc = crc,
                CompressedSize = comp,
                UncompressedSize = uncomp,
                LocalHeaderActual = offset + _shift,
                CentralRaw = raw,
                Z64UncompressedPos = zU,
                Z64CompressedPos = zC,
                Z64OffsetPos = zO,
            });
            p += recLen;
        }
    }

    private long LocateZip64Eocd(long stored)
    {
        foreach (var candidate in new[] { stored, stored + (_eocdPos - 20 - 56 - stored) })
        {
            if (candidate < 0 || candidate + 56 > _fs.Length) continue;
            if (BinaryPrimitives.ReadUInt32LittleEndian(ReadAt(candidate, 4)) == Z64EocdSig) return candidate;
        }
        // Search backwards from the locator.
        var from = Math.Max(0, _eocdPos - 20 - 4096);
        var buf = ReadAt(from, (int)(_eocdPos - 20 - from));
        for (var i = buf.Length - 56; i >= 0; i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i)) == Z64EocdSig) return from + i;
        return -1;
    }

    private byte[] ReadAt(long pos, int count)
    {
        var buf = new byte[count];
        _fs.Position = pos;
        _fs.ReadExactly(buf);
        return buf;
    }

    // ------------------------------------------------------------------------------------------------
    // Reading
    // ------------------------------------------------------------------------------------------------

    private long DataStart(ZipEntryRecord e)
    {
        var lh = ReadAt(e.LocalHeaderActual, 30);
        if (BinaryPrimitives.ReadUInt32LittleEndian(lh) != LocalSig)
            throw new InvalidDataException($"Corrupt ZIP: bad local header for '{e.Name}'.");
        return e.LocalHeaderActual + 30 + BinaryPrimitives.ReadUInt16LittleEndian(lh.AsSpan(26)) + BinaryPrimitives.ReadUInt16LittleEndian(lh.AsSpan(28));
    }

    /// <summary>Returns the uncompressed bytes of an entry.</summary>
    public byte[] Read(ZipEntryRecord e)
    {
        if (e.IsEncrypted) throw new NotSupportedException($"'{e.Name}' is encrypted.");
        if (!e.IsSupportedMethod) throw new NotSupportedException($"'{e.Name}' uses compression method {e.Method}, which cannot be rewritten (only Stored and Deflate).");
        if (e.CompressedSize > int.MaxValue || e.UncompressedSize > int.MaxValue) throw new NotSupportedException($"'{e.Name}' is too large.");
        var data = ReadAt(DataStart(e), (int)e.CompressedSize);
        if (e.Method == 0) return data;
        using var ms = new MemoryStream(data);
        using var inflate = new DeflateStream(ms, CompressionMode.Decompress);
        var output = new MemoryStream(e.UncompressedSize > 0 ? (int)e.UncompressedSize : data.Length * 3);
        inflate.CopyTo(output);
        return output.ToArray();
    }

    // ------------------------------------------------------------------------------------------------
    // Writing
    // ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Writes a copy of the archive with the given entries (by <see cref="ZipEntryRecord.Index"/>) replaced to
    /// <paramref name="destinationFile"/> (which must not be the source file).
    /// </summary>
    public void WriteTo(string destinationFile, IReadOnlyDictionary<int, byte[]> changes, bool preserveTimestamps)
    {
        using var dst = new FileStream(destinationFile, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        var sorted = _entries.OrderBy(e => e.LocalHeaderActual).ToList();
        var firstLocal = sorted.Count > 0 ? sorted[0].LocalHeaderActual : _cdActualStart;

        CopyRange(0, firstLocal, dst);

        var newLocal = new Dictionary<int, long>();
        var newInfo = new Dictionary<int, (uint Crc, long Comp, long Uncomp, ushort Time, ushort Date)>();
        var (nowTime, nowDate) = ToDos(DateTime.Now);

        for (var k = 0; k < sorted.Count; k++)
        {
            var e = sorted[k];
            var regionEnd = k + 1 < sorted.Count ? sorted[k + 1].LocalHeaderActual : _cdActualStart;
            newLocal[e.Index] = dst.Position;

            if (!changes.TryGetValue(e.Index, out var content))
            {
                CopyRange(e.LocalHeaderActual, regionEnd, dst);
                continue;
            }

            if (e.IsEncrypted || !e.IsSupportedMethod)
                throw new NotSupportedException($"'{e.Name}' cannot be rewritten (encrypted or unsupported compression).");

            var compressed = e.Method == 8 ? Deflate(content) : content;
            var crc = Crc32.Compute(content);
            var time = preserveTimestamps ? e.DosTime : nowTime;
            var date = preserveTimestamps ? e.DosDate : nowDate;

            var lh = ReadAt(e.LocalHeaderActual, 30);
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(lh.AsSpan(26));
            var extraLen = BinaryPrimitives.ReadUInt16LittleEndian(lh.AsSpan(28));
            var header = ReadAt(e.LocalHeaderActual, 30 + nameLen + extraLen);
            var flags = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)) & ~0x0008);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), flags);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), time);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), date);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), crc);

            var localComp32 = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(18));
            var localUncomp32 = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(22));
            var (zU, zC) = LocalZip64Positions(header, nameLen, extraLen, localUncomp32, localComp32);
            if (zU >= 0) BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(zU), (ulong)content.LongLength);
            else BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(22), Checked32(content.LongLength, e.Name));
            if (zC >= 0) BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(zC), (ulong)compressed.LongLength);
            else BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(18), Checked32(compressed.LongLength, e.Name));

            dst.Write(header);
            dst.Write(compressed);
            newInfo[e.Index] = (crc, compressed.LongLength, content.LongLength, time, date);
        }

        // Central directory (original order, patched copies of the original records)
        var cdStart = dst.Position;
        foreach (var e in _entries)
        {
            var raw = (byte[])e.CentralRaw.Clone();
            var stored = newLocal[e.Index] - _shift;
            if (e.Z64OffsetPos >= 0) BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(e.Z64OffsetPos), (ulong)stored);
            else BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(42), Checked32(stored, e.Name));

            if (newInfo.TryGetValue(e.Index, out var info))
            {
                var flags = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(8)) & ~0x0008);
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(8), flags);
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(12), info.Time);
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(14), info.Date);
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(16), info.Crc);
                if (e.Z64CompressedPos >= 0) BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(e.Z64CompressedPos), (ulong)info.Comp);
                else BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(20), Checked32(info.Comp, e.Name));
                if (e.Z64UncompressedPos >= 0) BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(e.Z64UncompressedPos), (ulong)info.Uncomp);
                else BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(24), Checked32(info.Uncomp, e.Name));
            }
            dst.Write(raw);
        }
        var cdSize = dst.Position - cdStart;

        // Zip64 end records (when present)
        if (_z64EocdPos >= 0 && _z64LocatorPos >= 0)
        {
            var z64Size = (long)BinaryPrimitives.ReadUInt64LittleEndian(ReadAt(_z64EocdPos + 4, 8));
            var z = ReadAt(_z64EocdPos, (int)(12 + z64Size));
            BinaryPrimitives.WriteUInt64LittleEndian(z.AsSpan(40), (ulong)cdSize);
            BinaryPrimitives.WriteUInt64LittleEndian(z.AsSpan(48), (ulong)(cdStart - _shift));
            var newZ64Pos = dst.Position;
            dst.Write(z);
            var loc = ReadAt(_z64LocatorPos, 20);
            BinaryPrimitives.WriteUInt64LittleEndian(loc.AsSpan(8), (ulong)(newZ64Pos - _shift));
            dst.Write(loc);
        }

        // End of central directory + comment + any trailing bytes, patched.
        var tail = ReadAt(_eocdPos, (int)(_fs.Length - _eocdPos));
        if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(12)) != 0xFFFFFFFF)
            BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(12), Checked32(cdSize, "central directory"));
        if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(16)) != 0xFFFFFFFF)
            BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(16), Checked32(cdStart - _shift, "central directory"));
        dst.Write(tail);
        dst.Flush(true);
    }

    private static (int U, int C) LocalZip64Positions(byte[] header, int nameLen, int extraLen, uint uncomp32, uint comp32)
    {
        int zU = -1, zC = -1;
        var e = 30 + nameLen;
        var end = e + extraLen;
        while (e + 4 <= end)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(e));
            var size = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(e + 2));
            if (id == 0x0001)
            {
                var f = e + 4;
                var limit = e + 4 + size;
                if (uncomp32 == 0xFFFFFFFF && f + 8 <= limit) { zU = f; f += 8; }
                if (comp32 == 0xFFFFFFFF && f + 8 <= limit) { zC = f; }
            }
            e += 4 + size;
        }
        return (zU, zC);
    }

    private static uint Checked32(long value, string what) =>
        value is >= 0 and < 0xFFFFFFFF ? (uint)value : throw new NotSupportedException($"'{what}' would need ZIP64 fields that the original archive does not have.");

    private void CopyRange(long from, long to, Stream dst)
    {
        if (to <= from) return;
        _fs.Position = from;
        var remaining = to - from;
        var buf = new byte[1 << 20];
        while (remaining > 0)
        {
            var n = _fs.Read(buf, 0, (int)Math.Min(buf.Length, remaining));
            if (n <= 0) throw new EndOfStreamException();
            dst.Write(buf, 0, n);
            remaining -= n;
        }
    }

    private static byte[] Deflate(byte[] content)
    {
        using var ms = new MemoryStream();
        using (var d = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            d.Write(content);
        return ms.ToArray();
    }

    private static (ushort Time, ushort Date) ToDos(DateTime t)
    {
        if (t.Year < 1980) t = new DateTime(1980, 1, 1);
        var time = (ushort)((t.Hour << 11) | (t.Minute << 5) | (t.Second / 2));
        var date = (ushort)(((t.Year - 1980) << 9) | (t.Month << 5) | t.Day);
        return (time, date);
    }
}

/// <summary>Standard CRC-32 (IEEE 802.3), as used by ZIP.</summary>
public static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    /// <summary>Continues a CRC: pass the previous result (0 to start).</summary>
    public static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        crc ^= 0xFFFFFFFFu;
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
