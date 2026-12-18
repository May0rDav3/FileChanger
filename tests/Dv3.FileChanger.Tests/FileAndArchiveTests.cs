using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Dv3.FileChanger.Core.Archives;
using Dv3.FileChanger.Core.Engine;
using Dv3.FileChanger.Core.Models;
using Dv3.FileChanger.Core.Text;

namespace Dv3.FileChanger.Tests;

public class FileAndArchiveTests
{
    static FileAndArchiveTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Theory]
    [InlineData("utf-8-bom")]
    [InlineData("utf-16le-bom")]
    [InlineData("utf-16be-bom")]
    [InlineData("windows-1252")]
    [InlineData("utf-8")]
    public async Task Encoding_and_bom_are_preserved(string kind)
    {
        using var dir = new TempDir();
        var text = "line one café\r\nKEY=old\r\nend ü\n";
        byte[] bytes = kind switch
        {
            "utf-8-bom" => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray(),
            "utf-16le-bom" => Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray(),
            "utf-16be-bom" => Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray(),
            "windows-1252" => Encoding.GetEncoding(1252).GetBytes(text),
            _ => new UTF8Encoding(false).GetBytes(text),
        };
        var file = dir.File("a.txt", bytes);
        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = file, Backup = BackupMode.None }, Rules.Of(ReplaceMode.Standard, ("old", "nouveau é")));
        Assert.Equal(1, report.TotalReplacements);

        var expected = text.Replace("old", "nouveau é");
        byte[] expectedBytes = kind switch
        {
            "utf-8-bom" => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(expected)).ToArray(),
            "utf-16le-bom" => Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(expected)).ToArray(),
            "utf-16be-bom" => Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(expected)).ToArray(),
            "windows-1252" => Encoding.GetEncoding(1252).GetBytes(expected),
            _ => new UTF8Encoding(false).GetBytes(expected),
        };
        Assert.Equal(expectedBytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void Unchanged_documents_round_trip_byte_for_byte()
    {
        var rnd = new Random(42);
        var binary = new byte[5000];
        rnd.NextBytes(binary);
        foreach (var sample in new[] { binary, Encoding.GetEncoding(1252).GetBytes("€‰ œ"), new byte[] { 0xEF, 0xBB, 0xBF, 0x41 } })
        {
            var doc = TextDocument.Decode(sample);
            Assert.Equal(sample, doc.Encode(doc.Text));
        }
    }

    [Fact]
    public async Task Unrepresentable_character_is_refused_not_mangled()
    {
        using var dir = new TempDir();
        var original = Encoding.GetEncoding(1252).GetBytes("price: café");
        var file = dir.File("a.txt", original);
        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = file, Backup = BackupMode.None }, Rules.Of(ReplaceMode.Standard, ("price", "価格")));
        Assert.Equal(1, report.Errors);
        Assert.Equal(original, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Binary_file_is_edited_byte_exactly()
    {
        using var dir = new TempDir();
        var bytes = new byte[] { 0, 1, 2, (byte)'A', (byte)'B', (byte)'C', 0xFF, 0x80, 0 };
        var file = dir.File("a.bin", bytes);
        await Rules.ReplaceAll(new JobSpec { TargetPath = file, Backup = BackupMode.None }, Rules.Of(ReplaceMode.Standard, ("ABC", "xyz")));
        Assert.Equal(new byte[] { 0, 1, 2, (byte)'x', (byte)'y', (byte)'z', 0xFF, 0x80, 0 }, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Single_file_in_place_makes_backup_and_keeps_timestamp()
    {
        using var dir = new TempDir();
        var file = dir.File("settings.config", Encoding.UTF8.GetBytes("host=old"));
        var stamp = new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, stamp);

        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = file }, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Single(report.Backups);
        Assert.Equal(dir.Combine("settings_backup.config"), report.Backups[0]);
        Assert.Equal("host=old", File.ReadAllText(report.Backups[0]));
        Assert.Equal("host=new", File.ReadAllText(file));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
    }

    [Fact]
    public async Task Folder_with_filter_recurse_and_backup()
    {
        using var dir = new TempDir();
        var root = dir.Combine("site");
        dir.File("site/web.config", Encoding.UTF8.GetBytes("<a v='old'/>"));
        dir.File("site/sub/app.config", Encoding.UTF8.GetBytes("old old"));
        dir.File("site/sub/readme.txt", Encoding.UTF8.GetBytes("old"));
        dir.File("site/bin/x.config", Encoding.UTF8.GetBytes("old"));

        var spec = new JobSpec { TargetPath = root, Include = "*.config", Exclude = "bin/", Recurse = true };
        var find = await Rules.FindAll(spec, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Equal(3, find.TotalHits);

        var report = await Rules.ReplaceAll(spec, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Equal(3, report.TotalReplacements);
        Assert.Equal("new new", File.ReadAllText(Path.Combine(root, "sub", "app.config")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, "sub", "readme.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, "bin", "x.config")));
        var backup = dir.Combine("site_backup");
        Assert.Equal("old old", File.ReadAllText(Path.Combine(backup, "sub", "app.config")));
        Assert.False(File.Exists(Path.Combine(backup, "sub", "readme.txt")));
    }

    [Fact]
    public async Task Folder_without_recurse_and_output_folder()
    {
        using var dir = new TempDir();
        var root = dir.Combine("in");
        dir.File("in/a.txt", Encoding.UTF8.GetBytes("old"));
        dir.File("in/b.txt", Encoding.UTF8.GetBytes("nothing"));
        dir.File("in/deep/c.txt", Encoding.UTF8.GetBytes("old"));
        var output = dir.Combine("out");

        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = root, Recurse = false, OutputPath = output, CopyUnchangedToOutput = true },
            Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Equal(1, report.TotalReplacements);
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, "a.txt")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(output, "a.txt")));
        Assert.Equal("nothing", File.ReadAllText(Path.Combine(output, "b.txt")));
        Assert.Empty(report.Backups);
    }

    // ---------------------------------------------------------------------------------------- ZIP

    private static string MakeZip(TempDir dir, string name = "pkg.zip")
    {
        var path = dir.Combine(name);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string entry, string content, CompressionLevel level)
            {
                var e = zip.CreateEntry(entry, level);
                e.LastWriteTime = new DateTimeOffset(2019, 1, 2, 3, 4, 6, TimeSpan.Zero);
                using var s = e.Open();
                s.Write(Encoding.UTF8.GetBytes(content));
            }
            Add("mimetype", "application/test", CompressionLevel.NoCompression);
            Add("conf/app.config", "<add key='Server' value='old-host'/>", CompressionLevel.Optimal);
            Add("conf/other.txt", "old but filtered out", CompressionLevel.Optimal);
            Add("big.txt", string.Concat(Enumerable.Repeat("lorem ipsum old dolor ", 2000)), CompressionLevel.Optimal);
            zip.Comment = "archive comment ✓";
        }
        return path;
    }

    /// <summary>Raw bytes of every local record (header+data) by entry name, used to prove untouched entries are byte-identical.</summary>
    private static Dictionary<string, byte[]> RawRecords(string zipPath)
    {
        var bytes = File.ReadAllBytes(zipPath);
        var result = new Dictionary<string, byte[]>();
        using var z = SurgicalZip.Open(zipPath);
        foreach (var e in z.Entries)
        {
            var p = (int)e.LocalHeaderActual;
            var n = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(p + 26));
            var x = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(p + 28));
            result[e.Name] = bytes.AsSpan(p, 30 + n + x + (int)e.CompressedSize).ToArray();
        }
        return result;
    }

    [Fact]
    public async Task Zip_entries_are_replaced_surgically()
    {
        using var dir = new TempDir();
        var zipPath = MakeZip(dir);
        var before = RawRecords(zipPath);

        var spec = new JobSpec { TargetPath = zipPath, Kind = TargetKind.Archive, Include = "*.config;big.txt" };
        var find = await Rules.FindAll(spec, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Equal(1 + 2000, find.TotalHits);

        var report = await Rules.ReplaceAll(spec, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Equal(2001, report.TotalReplacements);
        Assert.True(File.Exists(dir.Combine("pkg_backup.zip")));

        var after = RawRecords(zipPath);
        Assert.Equal(before["mimetype"], after["mimetype"]);              // untouched, byte-identical
        Assert.Equal(before["conf/other.txt"], after["conf/other.txt"]); // filtered out, byte-identical
        Assert.NotEqual(before["conf/app.config"], after["conf/app.config"]);

        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Equal("archive comment ✓", zip.Comment);
        Assert.Equal(new[] { "mimetype", "conf/app.config", "conf/other.txt", "big.txt" }, zip.Entries.Select(e => e.FullName));
        string Read(string n) { using var r = new StreamReader(zip.GetEntry(n)!.Open()); return r.ReadToEnd(); }
        Assert.Equal("<add key='Server' value='new-host'/>", Read("conf/app.config"));
        Assert.DoesNotContain("old", Read("big.txt"));
        Assert.Equal("old but filtered out", Read("conf/other.txt"));
        // timestamps preserved by default
        Assert.Equal(new DateTime(2019, 1, 2, 3, 4, 6), zip.GetEntry("conf/app.config")!.LastWriteTime.DateTime);
    }

    [Fact]
    public async Task Zip_output_mode_leaves_original_untouched()
    {
        using var dir = new TempDir();
        var zipPath = MakeZip(dir);
        var original = File.ReadAllBytes(zipPath);
        var output = dir.Combine("out", "pkg-new.zip");
        Directory.CreateDirectory(dir.Combine("out"));

        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = zipPath, OutputPath = output, Include = "*.config" },
            Rules.Of(ReplaceMode.Regex, ("value='([^']*)'", "value='[$1]'")));
        Assert.Equal(1, report.TotalReplacements);
        Assert.Equal(original, File.ReadAllBytes(zipPath));
        using var zip = ZipFile.OpenRead(output);
        using var r = new StreamReader(zip.GetEntry("conf/app.config")!.Open());
        Assert.Equal("<add key='Server' value='[old-host]'/>", r.ReadToEnd());
    }

    [Fact]
    public async Task Zip_interactive_replace_one_then_rescan()
    {
        using var dir = new TempDir();
        var zipPath = MakeZip(dir);
        var session = new ChangeSession(new JobSpec { TargetPath = zipPath, Include = "big.txt" }, Rules.Of(ReplaceMode.Standard, ("old", "NEW")));
        var find = await session.FindAllAsync();
        var first = find.Items[0].Hits[0];
        var result = await session.ReplaceOneAsync(first);
        Assert.True(result.Replaced, result.Message);
        Assert.Equal(1999, result.Refreshed!.Hits.Count);
        var again = await session.ReplaceOneAsync(first); // same hit again: gone now
        Assert.False(again.Replaced);
        Assert.Single(session.Backups);
    }

    [Fact]
    public async Task Zip_with_streamed_entries_data_descriptors()
    {
        using var dir = new TempDir();
        var path = dir.Combine("stream.zip");
        // Writing to a non-seekable stream forces data descriptors (flag bit 3).
        using (var fs = File.Create(path))
        using (var ns = new NonSeekable(fs))
        using (var zip = new ZipArchive(ns, ZipArchiveMode.Create))
        {
            foreach (var n in new[] { "a.txt", "b.txt" })
            {
                using var s = zip.CreateEntry(n).Open();
                s.Write(Encoding.UTF8.GetBytes($"{n}: old value"));
            }
        }
        await Rules.ReplaceAll(new JobSpec { TargetPath = path, Include = "a.txt", Backup = BackupMode.None }, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        using var z = ZipFile.OpenRead(path);
        using (var r = new StreamReader(z.GetEntry("a.txt")!.Open())) Assert.Equal("a.txt: new value", r.ReadToEnd());
        using (var r = new StreamReader(z.GetEntry("b.txt")!.Open())) Assert.Equal("b.txt: old value", r.ReadToEnd());
    }

    [Fact]
    public async Task SevenZip_archive_is_updated_with_7zip_when_installed()
    {
        var sevenZip = ArchiveHandlers.FindSevenZip(null);
        if (sevenZip is null) return; // 7-Zip not installed on this machine
        using var dir = new TempDir();
        dir.File("src/conf/app.config", Encoding.UTF8.GetBytes("server=old"));
        dir.File("src/keep.txt", Encoding.UTF8.GetBytes("old stays"));
        var archive = dir.Combine("test.7z");
        var psi = new ProcessStartInfo(sevenZip) { WorkingDirectory = dir.Combine("src"), UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "a", archive, "conf", "keep.txt" }) psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)!) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); }

        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = archive, Include = "*.config" }, Rules.Of(ReplaceMode.Standard, ("old", "new")));
        Assert.Equal(1, report.TotalReplacements);
        Assert.Equal(0, report.Errors);

        var find = await Rules.FindAll(new JobSpec { TargetPath = archive }, Rules.Of(ReplaceMode.Standard, ("new", "x"), ("old", "x")));
        var hits = find.Items.ToDictionary(i => i.Item.EntryPath!, i => i.Hits.Count);
        Assert.Equal(1, hits["conf/app.config"]);
        Assert.Equal(1, hits["keep.txt"]);
        Assert.Equal(2, find.TotalHits);
    }

    private sealed class NonSeekable(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
