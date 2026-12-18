namespace Dv3.FileChanger.Core.IO;

/// <summary>File writes that keep the file's identity and metadata.</summary>
public static class SafeFile
{
    /// <param name="UnixMode">Permission bits (rwx, setuid…) on Linux and macOS; null on Windows.</param>
    public sealed record Metadata(FileAttributes Attributes, DateTime CreationUtc, DateTime LastWriteUtc, DateTime LastAccessUtc,
        UnixFileMode? UnixMode = null);

    /// <summary>
    /// Whether the creation (birth) time can be set. Windows and macOS support it; on Linux .NET would
    /// silently set the last-write time instead, which would undo the timestamp handling.
    /// </summary>
    private static readonly bool CanSetCreationTime = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    public static Metadata Capture(string path)
    {
        var fi = new FileInfo(path);
        UnixFileMode? mode = OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(path);
        return new Metadata(fi.Attributes, fi.CreationTimeUtc, fi.LastWriteTimeUtc, fi.LastAccessTimeUtc, mode);
    }

    /// <summary>
    /// Overwrites the contents of an existing file in place (same file object, so the security descriptor,
    /// alternate data streams, owner and creation time stay as they are; on Linux/macOS the same inode, so
    /// owner, group, permissions, hard links and extended attributes stay as they are), then restores
    /// timestamps/attributes.
    /// </summary>
    public static void OverwriteInPlace(string path, byte[] content, bool preserveTimestamps)
    {
        var meta = Capture(path);
        WithWritable(path, meta, () =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
            fs.Write(content);
            fs.SetLength(content.Length);
            fs.Flush(true);
        });
        Restore(path, meta, preserveTimestamps);
    }

    /// <summary>Same as <see cref="OverwriteInPlace(string, byte[], bool)"/> but streams from another file.</summary>
    public static void OverwriteInPlaceFrom(string path, string sourceFile, bool preserveTimestamps)
    {
        var meta = Capture(path);
        WithWritable(path, meta, () =>
        {
            using var src = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, 1 << 20);
            src.CopyTo(fs);
            fs.SetLength(src.Length);
            fs.Flush(true);
        });
        Restore(path, meta, preserveTimestamps);
    }

    /// <summary>Writes a new file (output mode) and copies the metadata of <paramref name="templatePath"/> onto it.</summary>
    public static void WriteNew(string path, byte[] content, string templatePath, bool preserveTimestamps)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(content);
            fs.Flush(true);
        }
        var meta = Capture(templatePath);
        if (CanSetCreationTime) try { File.SetCreationTimeUtc(path, meta.CreationUtc); } catch (IOException) { }
        Restore(path, meta, preserveTimestamps);
    }

    /// <summary>Copies a file and carries over all of its timestamps and attributes.</summary>
    public static void CopyWithMetadata(string source, string destination, bool overwrite = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        if (overwrite && File.Exists(destination)) File.SetAttributes(destination, FileAttributes.Normal);
        File.Copy(source, destination, overwrite);
        var meta = Capture(source);
        try
        {
            File.SetAttributes(destination, meta.Attributes & ~FileAttributes.ReadOnly);
            if (CanSetCreationTime) File.SetCreationTimeUtc(destination, meta.CreationUtc);
            File.SetLastWriteTimeUtc(destination, meta.LastWriteUtc);
            File.SetLastAccessTimeUtc(destination, meta.LastAccessUtc);
            File.SetAttributes(destination, meta.Attributes);
            SetMode(destination, meta);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Copies a whole directory tree with metadata.</summary>
    public static int CopyDirectory(string source, string destination, CancellationToken ct = default)
    {
        var count = 0;
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(source, file);
            CopyWithMetadata(file, Path.Combine(destination, rel), overwrite: true);
            count++;
        }
        return count;
    }

    private static void WithWritable(string path, Metadata meta, Action action)
    {
        var readOnly = meta.Attributes.HasFlag(FileAttributes.ReadOnly);
        if (readOnly) File.SetAttributes(path, meta.Attributes & ~FileAttributes.ReadOnly);
        try { action(); }
        finally
        {
            if (readOnly) File.SetAttributes(path, meta.Attributes);
        }
    }

    /// <summary>
    /// Puts the exact permission bits back. File.SetAttributes only knows "read-only" and would
    /// otherwise widen or narrow group/other write access on Linux and macOS.
    /// </summary>
    private static void SetMode(string path, Metadata meta)
    {
        if (meta.UnixMode is { } mode && !OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
    }

    private static void Restore(string path, Metadata meta, bool preserveTimestamps)
    {
        try
        {
            var readOnly = meta.Attributes.HasFlag(FileAttributes.ReadOnly);
            if (readOnly) File.SetAttributes(path, meta.Attributes & ~FileAttributes.ReadOnly);
            if (preserveTimestamps) File.SetLastWriteTimeUtc(path, meta.LastWriteUtc);
            File.SetLastAccessTimeUtc(path, preserveTimestamps ? meta.LastAccessUtc : DateTime.UtcNow);
            File.SetAttributes(path, meta.Attributes);
            SetMode(path, meta);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
