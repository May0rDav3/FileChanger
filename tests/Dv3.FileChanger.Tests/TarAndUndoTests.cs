using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Dv3.FileChanger.Core.Archives;
using Dv3.FileChanger.Core.Engine;
using Dv3.FileChanger.Core.Models;
using SharpCompress.Compressors.BZip2;
using Xunit;

namespace Dv3.FileChanger.Tests;

public class TarAndUndoTests
{
    private static readonly string LongPath = "deep/" + string.Join("/", Enumerable.Repeat("very-long-folder-name", 6)) + "/settings.config";
    private static readonly DateTimeOffset Stamp = new(2021, 3, 4, 5, 6, 8, TimeSpan.Zero);

    private static byte[] MakeTar(TarEntryFormat format)
    {
        var ms = new MemoryStream();
        using (var w = new TarWriter(ms, format, leaveOpen: true))
        {
            void Add(string name, string text, UnixFileMode mode)
            {
                TarEntry e = format switch
                {
                    TarEntryFormat.Gnu => new GnuTarEntry(TarEntryType.RegularFile, name),
                    TarEntryFormat.Ustar => new UstarTarEntry(TarEntryType.RegularFile, name),
                    _ => new PaxTarEntry(TarEntryType.RegularFile, name),
                };
                e.DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text));
                e.Mode = mode;
                e.ModificationTime = Stamp;
                if (e is PosixTarEntry p) { p.UserName = "dave"; p.GroupName = "staff"; }
                w.WriteEntry(e);
            }
            w.WriteEntry(format == TarEntryFormat.Gnu ? new GnuTarEntry(TarEntryType.Directory, "conf/") : new PaxTarEntry(TarEntryType.Directory, "conf/"));
            Add("conf/app.config", "server=old;\nbackup=old-2\n", UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Add("keep.txt", "old stays here", UnixFileMode.UserRead | UnixFileMode.UserExecute);
            if (format != TarEntryFormat.Ustar) Add(LongPath, "deep old value", UnixFileMode.UserRead);
        }
        return ms.ToArray();
    }

    private static Dictionary<string, (string Text, UnixFileMode Mode, DateTimeOffset Time)> ReadTar(byte[] tar)
    {
        var result = new Dictionary<string, (string, UnixFileMode, DateTimeOffset)>();
        using var r = new TarReader(new MemoryStream(tar));
        while (r.GetNextEntry() is { } e)
        {
            if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            using var sr = new StreamReader(e.DataStream!, Encoding.UTF8);
            result[e.Name] = (sr.ReadToEnd(), e.Mode, e.ModificationTime);
        }
        return result;
    }

    /// <summary>gzip with FNAME, MTIME and OS set like gzip(1) would, so we can check the header survives.</summary>
    private static byte[] Gzip(byte[] data, string? name, uint mtime = 1_600_000_000)
    {
        var ms = new MemoryStream();
        var header = new List<byte> { 0x1F, 0x8B, 8, (byte)(name is null ? 0 : 0x08) };
        var t = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(t, mtime);
        header.AddRange(t);
        header.Add(2);       // XFL: max compression
        header.Add(3);       // OS: Unix
        if (name is not null) { header.AddRange(Encoding.Latin1.GetBytes(name)); header.Add(0); }
        ms.Write(header.ToArray());
        using (var d = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true)) d.Write(data);
        var trailer = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(trailer, Crc32.Compute(data));
        BinaryPrimitives.WriteUInt32LittleEndian(trailer.AsSpan(4), (uint)data.Length);
        ms.Write(trailer);
        return ms.ToArray();
    }

    private static byte[] Gunzip(byte[] gz)
    {
        using var s = new GZipStream(new MemoryStream(gz), CompressionMode.Decompress);
        var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    [Theory]
    [InlineData(TarEntryFormat.Pax)]
    [InlineData(TarEntryFormat.Gnu)]
    [InlineData(TarEntryFormat.Ustar)]
    public async Task Tar_entries_are_replaced_surgically(TarEntryFormat format)
    {
        using var dir = new TempDir();
        var original = MakeTar(format);
        var path = dir.File("bundle.tar", original);

        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = path, Include = "*.config" },
            Rules.Of(ReplaceMode.Standard, ("old", "brand-new")));

        Assert.Equal(0, report.Errors);
        var entries = ReadTar(File.ReadAllBytes(path));
        Assert.Equal("server=brand-new;\nbackup=brand-new-2\n", entries["conf/app.config"].Text);
        Assert.Equal("old stays here", entries["keep.txt"].Text);                       // filtered out: untouched
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, entries["conf/app.config"].Mode);
        Assert.Equal(Stamp, entries["conf/app.config"].Time);                              // timestamps preserved by default
        if (format != TarEntryFormat.Ustar) Assert.Equal("deep brand-new value", entries[LongPath].Text);
        Assert.True(File.Exists(dir.Combine("bundle_backup.tar")));

        // Everything before the first changed entry is byte-identical.
        var updated = File.ReadAllBytes(path);
        var firstHeader = IndexOfHeader(original, "conf/app.config");
        Assert.True(original.AsSpan(0, firstHeader).SequenceEqual(updated.AsSpan(0, firstHeader)));
    }

    private static int IndexOfHeader(byte[] tar, string name)
    {
        var needle = Encoding.ASCII.GetBytes(name);
        for (var off = 0; off + 512 <= tar.Length; off += 512)
            if (tar.AsSpan(off, needle.Length).SequenceEqual(needle) && TarStreamHandler.IsTarHeader(tar.AsSpan(off, 512))) return off;
        throw new InvalidOperationException("header not found");
    }

    [Fact]
    public async Task TarGz_keeps_gzip_header_and_is_valid()
    {
        using var dir = new TempDir();
        var gz = Gzip(MakeTar(TarEntryFormat.Pax), "bundle.tar");
        var path = dir.File("bundle.tgz", gz);
        var headerLength = 10 + "bundle.tar".Length + 1;

        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = path }, Rules.Of(ReplaceMode.Regex, (@"\bold\b", "NEW")));

        Assert.Equal(0, report.Errors);
        Assert.Equal(4, report.TotalReplacements);
        var updated = File.ReadAllBytes(path);
        Assert.True(gz.AsSpan(0, headerLength).SequenceEqual(updated.AsSpan(0, headerLength)));   // name, mtime, XFL, OS kept
        var entries = ReadTar(Gunzip(updated));
        Assert.Equal("NEW stays here", entries["keep.txt"].Text);
        Assert.Equal("deep NEW value", entries[LongPath].Text);

        var find = await Rules.FindAll(new JobSpec { TargetPath = path }, Rules.Of(ReplaceMode.Standard, ("NEW", "x")));
        Assert.Equal(4, find.TotalHits);
    }

    [Fact]
    public async Task Single_gzip_file_is_rewritten_and_named_from_header()
    {
        using var dir = new TempDir();
        var path = dir.File("notes.txt.gz", Gzip(Encoding.UTF8.GetBytes("line one old\r\nline two old\r\n"), "notes.txt"));

        var find = await Rules.FindAll(new JobSpec { TargetPath = path }, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Equal("notes.txt", find.Items.Single().Item.EntryPath);
        Assert.Equal(2, find.TotalHits);

        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = path, Backup = BackupMode.None }, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Equal(2, report.TotalReplacements);
        Assert.Equal("line one new\r\nline two new\r\n", Encoding.UTF8.GetString(Gunzip(File.ReadAllBytes(path))));
    }

    [Fact]
    public async Task Bzip2_file_round_trips()
    {
        using var dir = new TempDir();
        var ms = new MemoryStream();
        using (var bz = BZip2Stream.Create(ms, SharpCompress.Compressors.CompressionMode.Compress, false, leaveOpen: true))
            bz.Write(Encoding.UTF8.GetBytes("key=old\n"));
        var path = dir.File("data.cfg.bz2", ms.ToArray());

        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = path }, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Equal(1, report.TotalReplacements);

        using var read = BZip2Stream.Create(File.OpenRead(path), SharpCompress.Compressors.CompressionMode.Decompress, true);
        Assert.Equal("key=new\n", new StreamReader(read).ReadToEnd());
    }

    [Fact]
    public async Task TarGz_replace_one_hit_interactively()
    {
        using var dir = new TempDir();
        var path = dir.File("bundle.tar.gz", Gzip(MakeTar(TarEntryFormat.Gnu), null));
        var session = new ChangeSession(new JobSpec { TargetPath = path, Include = "*.config" }, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        var find = await session.FindAllAsync();
        var hit = find.Items.First(i => i.Item.EntryPath == "conf/app.config").Hits[0];

        var result = await session.ReplaceOneAsync(hit);

        Assert.True(result.Replaced);
        Assert.Single(result.Refreshed!.Hits);
        Assert.Equal("server=new;\nbackup=old-2\n", ReadTar(Gunzip(File.ReadAllBytes(path)))["conf/app.config"].Text);
    }

    [Theory]
    [InlineData("web.config", "web_backup.config")]
    [InlineData("site.tar.gz", "site_backup.tar.gz")]
    [InlineData("data.TAR.BZ2", "data_backup.TAR.BZ2")]
    [InlineData("notes.txt.gz", "notes.txt_backup.gz")]
    [InlineData(".gitignore", ".gitignore_backup")]
    [InlineData("Makefile", "Makefile_backup")]
    public void Backup_names_keep_compound_extensions(string file, string expected) =>
        Assert.Equal(expected, ChangeSession.BackupFileName(file));

    // ===================================================================================== undo

    [Fact]
    public async Task Undo_restores_files_bytes_and_timestamps()
    {
        using var dir = new TempDir();
        var a = dir.File("a.txt", Encoding.UTF8.GetBytes("alpha old"));
        var b = dir.File("sub/b.txt", new byte[] { 0xEF, 0xBB, 0xBF, (byte)'o', (byte)'l', (byte)'d' });
        var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, stamp);
        var beforeA = File.ReadAllBytes(a);
        var beforeB = File.ReadAllBytes(b);

        using var journal = new UndoJournal();
        var session = new ChangeSession(new JobSpec { TargetPath = dir.Path, Backup = BackupMode.None }, Rules.Of(ReplaceMode.Standard, ("old", "new")), journal);
        var report = await session.ReplaceAllAsync();
        Assert.Equal(2, report.Changed.Count);
        Assert.True(journal.CanUndo);
        Assert.Equal(2, session.LastUndoStep!.Files.Count);

        var undo = await journal.UndoAsync();

        Assert.NotNull(undo);
        Assert.Equal(2, undo!.Restored);
        Assert.Equal(beforeA, File.ReadAllBytes(a));
        Assert.Equal(beforeB, File.ReadAllBytes(b));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(a));
        Assert.False(journal.CanUndo);
    }

    [Fact]
    public async Task Undo_refuses_to_overwrite_later_edits_unless_forced()
    {
        using var dir = new TempDir();
        var a = dir.File("a.txt", Encoding.UTF8.GetBytes("old"));
        using var journal = new UndoJournal();
        await new ChangeSession(new JobSpec { TargetPath = a, Backup = BackupMode.None }, Rules.Of(ReplaceMode.Standard, ("old", "new")), journal).ReplaceAllAsync();
        File.WriteAllText(a, "edited by someone else");

        var blocked = await journal.UndoAsync();
        Assert.True(blocked!.Blocked);
        Assert.Equal("edited by someone else", File.ReadAllText(a));
        Assert.True(journal.CanUndo);

        var forced = await journal.UndoAsync(force: true);
        Assert.Equal(1, forced!.Restored);
        Assert.Equal("old", File.ReadAllText(a));
    }

    [Fact]
    public async Task Undo_in_output_mode_removes_created_copies_and_steps_stack()
    {
        using var dir = new TempDir();
        var zip = dir.Combine("pkg.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var s = new StreamWriter(z.CreateEntry("cfg/app.config").Open())) s.Write("old old");
        var output = dir.Combine("out", "pkg.zip");
        using var journal = new UndoJournal();
        var session = new ChangeSession(new JobSpec { TargetPath = zip, OutputPath = output }, Rules.Of(ReplaceMode.Standard, ("old", "new")), journal);

        var hit = (await session.FindAllAsync()).Items.Single().Hits[0];
        await session.ReplaceOneAsync(hit);                    // step 1: creates out/pkg.zip
        var afterFirst = File.ReadAllBytes(output);
        await session.ReplaceAllAsync();                       // step 2: changes it again
        Assert.Equal(2, journal.Steps.Count);

        await journal.UndoAsync();
        Assert.Equal(afterFirst, File.ReadAllBytes(output));
        await journal.UndoAsync();
        Assert.False(File.Exists(output));
        Assert.False(journal.CanUndo);

        // The session reads the original again once its output copy is gone.
        Assert.Equal(2, (await session.FindAllAsync()).TotalHits);
    }
}
