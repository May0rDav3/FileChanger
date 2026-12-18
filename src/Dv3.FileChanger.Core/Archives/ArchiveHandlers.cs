using System.Diagnostics;
using System.Text;
using Dv3.FileChanger.Core.IO;
using SharpCompress.Archives;

namespace Dv3.FileChanger.Core.Archives;

public sealed record ArchiveEntryInfo(string Path, long Size, bool Readable, string? Problem, DateTime? Modified);

/// <summary>Read and (where possible) write access to the files inside an archive.</summary>
public interface IArchiveHandler : IDisposable
{
    string Format { get; }
    bool CanWrite { get; }
    string? WriteUnavailableReason { get; }
    IReadOnlyList<ArchiveEntryInfo> Entries { get; }

    /// <summary>Reads the given entries (in archive order) and passes their bytes to <paramref name="onEntry"/>.</summary>
    void ReadEntries(ISet<string> paths, Action<ArchiveEntryInfo, byte[]> onEntry, CancellationToken ct);

    /// <summary>Replaces entries (by path) inside <paramref name="archivePath"/> – the file this handler was opened on.</summary>
    void Commit(string archivePath, IReadOnlyDictionary<string, byte[]> changes, bool preserveTimestamps, CancellationToken ct);
}

public static class ArchiveHandlers
{
    public static readonly string[] SevenZipWritable = { ".7z", ".wim" };
    /// <summary>TAR and single-stream gzip / bzip2 – read and written natively.</summary>
    public static readonly string[] NativeStreamFormats = { ".tar", ".gz", ".tgz", ".gzip", ".bz2", ".tbz", ".tbz2" };
    public static readonly string[] ReadOnlyFormats = { ".xz", ".txz", ".lz", ".zst" };
    public static readonly string[] ZipFamily =
    {
        ".zip", ".jar", ".war", ".ear", ".apk", ".aar", ".nupkg", ".vsix", ".xpi", ".epub", ".docx", ".xlsx", ".pptx",
        ".docm", ".xlsm", ".pptm", ".odt", ".ods", ".odp", ".ipa", ".appx", ".msix", ".kmz", ".3mf", ".cbz", ".whl",
    };

    /// <summary>True when the path is (very likely) an archive we can open.</summary>
    public static bool IsArchive(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ZipFamily.Contains(ext) || SevenZipWritable.Contains(ext) || NativeStreamFormats.Contains(ext) || ReadOnlyFormats.Contains(ext) || ext == ".rar") return true;
        return File.Exists(path) && SurgicalZip.IsZipFile(path) && ext is not (".exe" or ".dll");
    }

    public static IArchiveHandler Open(string path, string? sevenZipPath, string? rarPath)
    {
        if (SurgicalZip.IsZipFile(path)) return new ZipHandler(path);
        if (TarStreamHandler.CanHandle(path)) return new TarStreamHandler(path);
        return new ExternalArchiveHandler(path, sevenZipPath, rarPath);
    }

    public static string? FindSevenZip(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        if (!OperatingSystem.IsWindows())
            // 7zz is the official 7-Zip for Linux/macOS; 7z and 7za come from p7zip.
            return FindOnPath("7zz") ?? FindOnPath("7z") ?? FindOnPath("7za");
        foreach (var candidate in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "7-Zip", "7z.exe"),
                 })
            if (File.Exists(candidate)) return candidate;
        return FindOnPath("7z.exe") ?? FindOnPath("7za.exe");
    }

    public static string? FindRar(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        if (!OperatingSystem.IsWindows()) return FindOnPath("rar");
        foreach (var candidate in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinRAR", "Rar.exe"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "WinRAR", "Rar.exe"),
                 })
            if (File.Exists(candidate)) return candidate;
        return FindOnPath("rar.exe");
    }

    private static string? FindOnPath(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    internal static string NormalizeEntry(string p) => p.Replace('\\', '/');
}

/// <summary>ZIP family – handled natively and surgically.</summary>
internal sealed class ZipHandler : IArchiveHandler
{
    private SurgicalZip? _zip;
    private readonly Dictionary<string, ZipEntryRecord> _byPath = new(StringComparer.Ordinal);

    public ZipHandler(string path)
    {
        _zip = SurgicalZip.Open(path);
        var list = new List<ArchiveEntryInfo>();
        foreach (var e in _zip.Entries)
        {
            if (e.IsDirectory) continue;
            var key = ArchiveHandlers.NormalizeEntry(e.Name);
            _byPath.TryAdd(key, e);
            string? problem = e.IsEncrypted ? "encrypted" : !e.IsSupportedMethod ? $"compression method {e.Method} not supported" : null;
            list.Add(new ArchiveEntryInfo(key, e.UncompressedSize, problem is null, problem, e.LastModified));
        }
        Entries = list;
    }

    public string Format => "ZIP";
    public bool CanWrite => true;
    public string? WriteUnavailableReason => null;
    public IReadOnlyList<ArchiveEntryInfo> Entries { get; }

    public void ReadEntries(ISet<string> paths, Action<ArchiveEntryInfo, byte[]> onEntry, CancellationToken ct)
    {
        foreach (var info in Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!paths.Contains(info.Path) || !info.Readable) continue;
            onEntry(info, _zip!.Read(_byPath[info.Path]));
        }
    }

    public void Commit(string archivePath, IReadOnlyDictionary<string, byte[]> changes, bool preserveTimestamps, CancellationToken ct)
    {
        if (changes.Count == 0) return;
        var byIndex = changes.ToDictionary(c => _byPath[c.Key].Index, c => c.Value);
        var temp = archivePath + ".dv3tmp";
        try
        {
            _zip!.WriteTo(temp, byIndex, preserveTimestamps);
            _zip.Dispose();
            _zip = null;
            SafeFile.OverwriteInPlaceFrom(archivePath, temp, preserveTimestamps);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public void Dispose() => _zip?.Dispose();
}

/// <summary>7z / RAR / TAR … read with SharpCompress, written with the installed 7-Zip or WinRAR command line tools.</summary>
internal sealed class ExternalArchiveHandler : IArchiveHandler
{
    private readonly string _path;
    private readonly string? _tool;
    private readonly bool _isRar;

    public ExternalArchiveHandler(string path, string? sevenZipPath, string? rarPath)
    {
        _path = path;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        _isRar = ext == ".rar";
        Format = ext.TrimStart('.').ToUpperInvariant();

        using (var archive = ArchiveFactory.OpenArchive(path))
        {
            Entries = archive.Entries
                .Where(e => !e.IsDirectory && e.Key is not null)
                .Select(e => new ArchiveEntryInfo(ArchiveHandlers.NormalizeEntry(e.Key!), e.Size,
                    !e.IsEncrypted, e.IsEncrypted ? "encrypted" : null, e.LastModifiedTime))
                .ToList();
        }

        if (_isRar)
        {
            _tool = ArchiveHandlers.FindRar(rarPath);
            WriteUnavailableReason = _tool is null ? (OperatingSystem.IsWindows() ? "Writing RAR archives needs WinRAR (Rar.exe). Install WinRAR or set its path in Settings." : "Writing RAR archives needs the rar command (RARLAB's RAR for Linux/macOS). Install it or pass --rar <path>.") : null;
        }
        else if (ArchiveHandlers.SevenZipWritable.Contains(ext))
        {
            _tool = ArchiveHandlers.FindSevenZip(sevenZipPath);
            WriteUnavailableReason = _tool is null ? (OperatingSystem.IsWindows() ? $"Writing {Format} archives needs 7-Zip (7z.exe). Install 7-Zip or set its path in Settings." : $"Writing {Format} archives needs 7-Zip (7zz or 7z on PATH, e.g. the 7zip or p7zip-full package). Install it or pass --7z <path>.") : null;
        }
        else
        {
            WriteUnavailableReason = $"{Format} files are single compressed streams and cannot be updated in place; extract, change and recompress them instead.";
        }
    }

    public string Format { get; }
    public bool CanWrite => _tool is not null && WriteUnavailableReason is null;
    public string? WriteUnavailableReason { get; }
    public IReadOnlyList<ArchiveEntryInfo> Entries { get; }

    public void ReadEntries(ISet<string> paths, Action<ArchiveEntryInfo, byte[]> onEntry, CancellationToken ct)
    {
        var byPath = Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
        using var archive = ArchiveFactory.OpenArchive(_path);
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory || entry.Key is null) continue;
            var key = ArchiveHandlers.NormalizeEntry(entry.Key);
            if (!paths.Contains(key) || !byPath.TryGetValue(key, out var info) || !info.Readable) continue;
            using var ms = new MemoryStream();
            using (var s = reader.OpenEntryStream()) s.CopyTo(ms);
            onEntry(info, ms.ToArray());
        }
    }

    public void Commit(string archivePath, IReadOnlyDictionary<string, byte[]> changes, bool preserveTimestamps, CancellationToken ct)
    {
        if (changes.Count == 0) return;
        if (!CanWrite) throw new NotSupportedException(WriteUnavailableReason);

        var work = Path.Combine(Path.GetTempPath(), "Dv3FileChanger", Guid.NewGuid().ToString("N"));
        var stage = Path.Combine(work, "stage");
        Directory.CreateDirectory(stage);
        try
        {
            var byPath = Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
            var listFile = Path.Combine(work, "files.lst");
            var rels = new List<string>();
            foreach (var (entry, bytes) in changes)
            {
                var rel = entry.Replace('/', Path.DirectorySeparatorChar);
                var full = Path.GetFullPath(Path.Combine(stage, rel));
                if (!full.StartsWith(stage + Path.DirectorySeparatorChar, PathCompare.Comparison)) throw new InvalidDataException($"Unsafe entry path '{entry}'.");
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllBytes(full, bytes);
                if (preserveTimestamps && byPath.TryGetValue(entry, out var info) && info.Modified is { } m && m.Year > 1980)
                    File.SetLastWriteTime(full, m);
                rels.Add(rel);
            }
            File.WriteAllLines(listFile, rels, new UTF8Encoding(false));

            var workArchive = Path.Combine(work, "archive" + Path.GetExtension(archivePath));
            File.Copy(archivePath, workArchive);

            var args = _isRar
                ? new[] { "a", "-y", "-idq", "-scfl", workArchive, "@" + listFile }
                : new[] { "a", "-y", "-bd", "-spd", "-scsUTF-8", workArchive, "@" + listFile };
            Run(_tool!, args, stage, ct);
            SafeFile.OverwriteInPlaceFrom(archivePath, workArchive, preserveTimestamps);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void Run(string exe, IEnumerable<string> args, string cwd, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exe}.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        p.WaitForExitAsync(ct).GetAwaiter().GetResult();
        if (p.ExitCode != 0)
            throw new IOException($"{Path.GetFileName(exe)} failed (exit {p.ExitCode}): {stderr.Result.Trim()} {stdout.Result.Trim()}".Trim());
    }

    public void Dispose() { }
}
