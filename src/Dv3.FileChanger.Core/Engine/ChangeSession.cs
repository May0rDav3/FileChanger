using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Dv3.FileChanger.Core.Archives;
using Dv3.FileChanger.Core.IO;
using Dv3.FileChanger.Core.Matching;
using Dv3.FileChanger.Core.Models;
using Dv3.FileChanger.Core.Text;

namespace Dv3.FileChanger.Core.Engine;

/// <summary>Outcome of replacing a single hit.</summary>
public sealed record ReplaceOneResult(bool Replaced, string Message, ItemHits? Refreshed);

/// <summary>
/// Runs find / replace operations for one target with one rule list. A session remembers which files were already backed
/// up or written to the output location, so repeated interactive replacements accumulate correctly.
/// </summary>
public sealed class ChangeSession
{
    public const int MaxHitsPerItem = 10_000;

    private readonly IReadOnlyList<IRuleMatcher> _matchers;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _effective = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _backedUp = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _backups = new();
    private string? _folderBackupRoot;
    private bool _fullBackupDone;

    /// <exception cref="RuleCompileException">A pair is invalid.</exception>
    /// <exception cref="FileNotFoundException">The target does not exist.</exception>
    public ChangeSession(JobSpec spec, RuleList rules, UndoJournal? journal = null)
    {
        Journal = journal;
        Spec = spec.Clone();
        Rules = rules.Clone();
        if (string.IsNullOrWhiteSpace(Spec.TargetPath)) throw new ArgumentException("No target selected.");
        RootPath = Path.GetFullPath(Spec.TargetPath.Trim().Trim('"'));
        if (!File.Exists(RootPath) && !Directory.Exists(RootPath)) throw new FileNotFoundException($"Target not found: {RootPath}", RootPath);
        Kind = ResolveKind(RootPath, Spec.Kind);
        if (Kind == TargetKind.Folder && !Directory.Exists(RootPath)) throw new ArgumentException("The target is a file, not a folder.");
        if (Kind != TargetKind.Folder && !File.Exists(RootPath)) throw new ArgumentException("The target is a folder, not a file.");

        if (!string.IsNullOrWhiteSpace(Spec.OutputPath))
        {
            OutputRoot = Path.GetFullPath(Spec.OutputPath.Trim().Trim('"'));
            if (string.Equals(OutputRoot.TrimEnd('\\', '/'), RootPath.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                OutputRoot = null; // output == input means "in place"
        }

        _matchers = MatcherFactory.Compile(Rules);
        Filter = new FileFilter(Spec.Include, Spec.Exclude);
    }

    public JobSpec Spec { get; }
    public RuleList Rules { get; }
    public string RootPath { get; }
    public TargetKind Kind { get; }
    public string? OutputRoot { get; }
    public FileFilter Filter { get; }
    public bool HasRules => _matchers.Count > 0;
    /// <summary>When set, every write is recorded so it can be undone.</summary>
    public UndoJournal? Journal { get; }
    private UndoJournal.Recorder? _recorder;
    /// <summary>The undo step created by the most recent Replace / Replace All (null when nothing was written).</summary>
    public UndoStep? LastUndoStep { get; private set; }

    private void BeginRecording(string description)
    {
        LastUndoStep = null;
        _recorder = Journal?.Begin(description);
    }

    private void EndRecording()
    {
        var r = _recorder;
        _recorder = null;
        if (r is not null) LastUndoStep = r.Complete();
    }
    public IReadOnlyList<string> Backups { get { lock (_gate) return _backups.ToList(); } }

    public event Action<LogEntry>? Logged;

    public static TargetKind ResolveKind(string path, TargetKind requested)
    {
        if (requested != TargetKind.Auto) return requested;
        if (Directory.Exists(path)) return TargetKind.Folder;
        return ArchiveHandlers.IsArchive(path) ? TargetKind.Archive : TargetKind.File;
    }

    // ============================================================================================
    // Find
    // ============================================================================================

    public Task<FindReport> FindAllAsync(IProgress<ProgressInfo>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => FindAll(progress, ct), ct);

    private FindReport FindAll(IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var report = new FindReport();
        var sw = Stopwatch.StartNew();
        void Log(LogLevel l, string m, ItemRef? i = null) => AddLog(report.Log, l, m, i);
        try
        {
            if (Kind == TargetKind.Archive)
            {
                ScanArchive(RootPath, report.Items, Log, progress, ct, out var scanned, out var skipped);
                report.ItemsScanned = scanned;
                report.ItemsSkipped = skipped;
            }
            else
            {
                var files = EnumerateFiles(ct).ToList();
                var bag = new ConcurrentBag<ItemHits>();
                int done = 0, skipped = 0;
                Parallel.ForEach(files, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount }, file =>
                {
                    var item = ItemFor(file);
                    try
                    {
                        var doc = LoadFile(file, item, Log);
                        if (doc is null) { Interlocked.Increment(ref skipped); return; }
                        var hits = Scan(item, doc, Log, ct);
                        if (hits.Hits.Count > 0) bag.Add(hits);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        Interlocked.Increment(ref skipped);
                        Log(LogLevel.Error, $"Cannot read: {ex.Message}", item);
                    }
                    finally
                    {
                        var d = Interlocked.Increment(ref done);
                        if (d % 16 == 0 || d == files.Count) progress?.Report(new ProgressInfo(d, files.Count, item.RelativeDisplay));
                    }
                });
                report.Items.AddRange(bag.OrderBy(i => i.Item.ContainerPath, StringComparer.OrdinalIgnoreCase));
                report.ItemsScanned = files.Count - skipped;
                report.ItemsSkipped = skipped;
            }
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            Log(LogLevel.Warning, "Search cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            Log(LogLevel.Error, ex.Message);
        }
        report.Elapsed = sw.Elapsed;
        if (!report.Cancelled)
            Log(report.TotalHits > 0 ? LogLevel.Success : LogLevel.Info,
                $"Found {report.TotalHits:N0} match(es) in {report.Items.Count:N0} of {report.ItemsScanned:N0} file(s) in {sw.Elapsed.TotalSeconds:0.00}s.");
        return report;
    }

    private void ScanArchive(string archive, List<ItemHits> into, Action<LogLevel, string, ItemRef?> log,
        IProgress<ProgressInfo>? progress, CancellationToken ct, out int scanned, out int skipped)
    {
        using var handler = ArchiveHandlers.Open(EffectivePath(archive), Spec.SevenZipPath, Spec.RarPath);
        var wanted = SelectEntries(handler, archive, log, out skipped);
        int done = 0, sk = 0;
        handler.ReadEntries(wanted.Select(e => e.Path).ToHashSet(StringComparer.Ordinal), (info, bytes) =>
        {
            var item = new ItemRef(archive, info.Path, info.Path);
            var doc = DecodeChecked(bytes, item, log, singleFile: false);
            if (doc is null) sk++;
            else
            {
                var hits = Scan(item, doc, log, ct);
                if (hits.Hits.Count > 0) into.Add(hits);
            }
            done++;
            progress?.Report(new ProgressInfo(done, wanted.Count, info.Path));
        }, ct);
        scanned = done - sk;
        skipped += sk;
    }

    private List<ArchiveEntryInfo> SelectEntries(IArchiveHandler handler, string archive, Action<LogLevel, string, ItemRef?> log, out int skipped)
    {
        skipped = 0;
        var list = new List<ArchiveEntryInfo>();
        foreach (var e in handler.Entries)
        {
            if (!Filter.IsMatch(e.Path)) continue;
            if (!e.Readable)
            {
                skipped++;
                log(LogLevel.Warning, $"Skipped ({e.Problem}).", new ItemRef(archive, e.Path, e.Path));
                continue;
            }
            if (Spec.MaxFileSizeBytes > 0 && e.Size > Spec.MaxFileSizeBytes)
            {
                skipped++;
                log(LogLevel.Warning, $"Skipped (larger than {Spec.MaxFileSizeBytes / 1048576} MB).", new ItemRef(archive, e.Path, e.Path));
                continue;
            }
            list.Add(e);
        }
        return list;
    }

    private ItemHits Scan(ItemRef item, TextDocument doc, Action<LogLevel, string, ItemRef?> log, CancellationToken ct)
    {
        var result = new ItemHits { Item = item, Info = new TextInfo(doc.EncodingLabel, doc.LineEndings, doc.IsBinary, doc.ByteLength) };
        LineIndex? lines = null;
        foreach (var m in _matchers)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<TextEdit> edits;
            try { edits = EditApplier.Normalize(m.FindEdits(doc.Text, ct)); }
            catch (DocumentNotApplicableException ex)
            {
                log(ex.IsExpected ? LogLevel.Info : LogLevel.Warning, ex.Message, item);
                if (ex.IsExpected) break; // the same reason applies to every pair
                continue;
            }
            if (edits.Count == 0) continue;
            lines ??= new LineIndex(doc.Text);
            foreach (var e in edits)
            {
                if (result.Hits.Count >= MaxHitsPerItem)
                {
                    log(LogLevel.Warning, $"More than {MaxHitsPerItem:N0} matches – only the first {MaxHitsPerItem:N0} are listed (Replace All still changes all of them).", item);
                    return result;
                }
                var line = lines.LineOf(e.Start);
                var lineStart = lines.LineStart(line);
                var text = lines.LineText(line);
                var lineOffset = e.Start - lineStart;
                // Trim very long lines around the match for display.
                if (text.Length > 400)
                {
                    var from = Math.Max(0, Math.Min(lineOffset - 120, text.Length - 400));
                    text = (from > 0 ? "…" : "") + text.Substring(from, Math.Min(400, text.Length - from));
                    lineOffset = lineOffset - from + (from > 0 ? 1 : 0);
                }
                result.Hits.Add(new Hit
                {
                    Item = item,
                    PairIndex = m.PairIndex,
                    Start = e.Start,
                    Length = e.Length,
                    Line = line,
                    Column = e.Start - lineStart + 1,
                    MatchText = e.Original,
                    ReplacementText = e.Replacement,
                    LineText = text,
                    LineOffset = Math.Clamp(lineOffset, 0, text.Length),
                });
            }
        }
        result.Hits.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.PairIndex.CompareTo(b.PairIndex));
        return result;
    }

    // ============================================================================================
    // Replace all
    // ============================================================================================

    public Task<ReplaceReport> ReplaceAllAsync(IProgress<ProgressInfo>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => ReplaceAll(progress, ct), ct);

    private ReplaceReport ReplaceAll(IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        BeginRecording($"Replace All in {Path.GetFileName(RootPath.TrimEnd('\\', '/'))}");
        try { return ReplaceAllCore(progress, ct); }
        finally { EndRecording(); }
    }

    private ReplaceReport ReplaceAllCore(IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var report = new ReplaceReport();
        var sw = Stopwatch.StartNew();
        void Log(LogLevel l, string m, ItemRef? i = null) => AddLog(report.Log, l, m, i);
        var changed = new ConcurrentBag<ChangedItem>();
        var errors = 0;
        try
        {
            if (Kind == TargetKind.Archive)
            {
                ReplaceInArchive(RootPath, changed, Log, progress, ct, out var scanned, out var skipped, ref errors);
                report.ItemsScanned = scanned;
                report.ItemsSkipped = skipped;
            }
            else
            {
                var files = EnumerateFiles(ct).ToList();
                int done = 0, skipped = 0;
                Parallel.ForEach(files, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount }, file =>
                {
                    var item = ItemFor(file);
                    try
                    {
                        var doc = LoadFile(file, item, Log);
                        if (doc is null) { Interlocked.Increment(ref skipped); return; }
                        var (text, count) = Transform(doc, item, Log, ct);
                        if (count == 0) return;
                        var bytes = doc.Encode(text);
                        var written = WriteFile(file, bytes);
                        changed.Add(new ChangedItem(item, count, written));
                        Log(LogLevel.Success, $"{count:N0} replacement(s) written.", item);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (EncoderFallbackException)
                    {
                        Interlocked.Increment(ref errors);
                        Log(LogLevel.Error, "Not changed: the replacement contains characters that the file's encoding cannot store.", item);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        Interlocked.Increment(ref errors);
                        Log(LogLevel.Error, $"Not changed: {ex.Message}", item);
                    }
                    finally
                    {
                        var d = Interlocked.Increment(ref done);
                        if (d % 8 == 0 || d == files.Count) progress?.Report(new ProgressInfo(d, files.Count, item.RelativeDisplay));
                    }
                });
                report.ItemsScanned = files.Count - skipped;
                report.ItemsSkipped = skipped;

                if (OutputRoot is not null && Spec.CopyUnchangedToOutput)
                    CopyUnchanged(changed.Select(c => c.Item.ContainerPath).ToHashSet(StringComparer.OrdinalIgnoreCase), Log, ct);
            }
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            Log(LogLevel.Warning, "Replace cancelled – files already written stay changed (backups were made first).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            errors++;
            Log(LogLevel.Error, ex.Message);
        }

        report.Changed.AddRange(changed.OrderBy(c => c.Item.Display, StringComparer.OrdinalIgnoreCase));
        report.Errors = errors;
        report.Backups.AddRange(Backups);
        report.Elapsed = sw.Elapsed;
        Log(report.Changed.Count > 0 ? LogLevel.Success : LogLevel.Info,
            $"Replaced {report.TotalReplacements:N0} match(es) in {report.Changed.Count:N0} file(s) in {sw.Elapsed.TotalSeconds:0.00}s" +
            (errors > 0 ? $" – {errors} error(s)." : "."));
        return report;
    }

    private void ReplaceInArchive(string archive, ConcurrentBag<ChangedItem> changed, Action<LogLevel, string, ItemRef?> log,
        IProgress<ProgressInfo>? progress, CancellationToken ct, out int scanned, out int skipped, ref int errors)
    {
        var changes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        using var handler = ArchiveHandlers.Open(EffectivePath(archive), Spec.SevenZipPath, Spec.RarPath);
        var wanted = SelectEntries(handler, archive, log, out skipped);
        int done = 0, sk = 0, localErrors = 0;
        handler.ReadEntries(wanted.Select(e => e.Path).ToHashSet(StringComparer.Ordinal), (info, bytes) =>
        {
            var item = new ItemRef(archive, info.Path, info.Path);
            done++;
            progress?.Report(new ProgressInfo(done, wanted.Count, info.Path));
            var doc = DecodeChecked(bytes, item, log, singleFile: false);
            if (doc is null) { sk++; return; }
            var (text, count) = Transform(doc, item, log, ct);
            if (count == 0) return;
            try
            {
                changes[info.Path] = doc.Encode(text);
                counts[info.Path] = count;
            }
            catch (EncoderFallbackException)
            {
                localErrors++;
                log(LogLevel.Error, "Not changed: the replacement contains characters that the file's encoding cannot store.", item);
            }
        }, ct);
        scanned = done - sk;
        skipped += sk;
        errors += localErrors;

        if (changes.Count == 0) return;
        if (!handler.CanWrite)
        {
            errors++;
            log(LogLevel.Error, $"{changes.Count} entr(ies) would change, but the archive cannot be written: {handler.WriteUnavailableReason}", null);
            return;
        }

        var target = PrepareArchiveForWrite(archive);
        handler.Commit(target, changes, Spec.PreserveTimestamps, ct);
        foreach (var (path, count) in counts.Where(c => changes.ContainsKey(c.Key)))
        {
            var item = new ItemRef(archive, path, path);
            changed.Add(new ChangedItem(item, count, target));
            log(LogLevel.Success, $"{count:N0} replacement(s) written.", item);
        }
    }

    private (string Text, int Count) Transform(TextDocument doc, ItemRef item, Action<LogLevel, string, ItemRef?> log, CancellationToken ct)
    {
        var text = doc.Text;
        var total = 0;
        foreach (var m in _matchers)
        {
            try
            {
                var (t, c) = EditApplier.ApplyAll(text, new[] { m }, ct);
                text = t;
                total += c;
            }
            catch (DocumentNotApplicableException ex)
            {
                log(ex.IsExpected ? LogLevel.Info : LogLevel.Warning, ex.Message, item);
                if (ex.IsExpected) break;
            }
        }
        return (text, total);
    }

    private void CopyUnchanged(HashSet<string> changed, Action<LogLevel, string, ItemRef?> log, CancellationToken ct)
    {
        var copied = 0;
        if (Kind == TargetKind.File)
        {
            if (!changed.Contains(RootPath)) { SafeFile.CopyWithMetadata(RootPath, MapOutput(RootPath), overwrite: true); copied++; }
        }
        else
        {
            var options = new EnumerationOptions { RecurseSubdirectories = Spec.Recurse, IgnoreInaccessible = true, AttributesToSkip = 0 };
            foreach (var file in Directory.EnumerateFiles(RootPath, "*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (changed.Contains(file) || IsInside(file, OutputRoot) || IsInside(file, _folderBackupRoot)) continue;
                SafeFile.CopyWithMetadata(file, MapOutput(file), overwrite: true);
                copied++;
            }
        }
        if (copied > 0) log(LogLevel.Info, $"Copied {copied:N0} unchanged file(s) to the output.", null);
    }

    // ============================================================================================
    // Interactive operations
    // ============================================================================================

    /// <summary>Loads the current content of an item for the preview.</summary>
    public Task<TextDocument?> LoadDocumentAsync(ItemRef item, CancellationToken ct = default) =>
        Task.Run(() => LoadDocument(item, ct), ct);

    private TextDocument? LoadDocument(ItemRef item, CancellationToken ct)
    {
        var bytes = ReadItemBytes(item, ct);
        return bytes is null ? null : DecodeChecked(bytes, item, (_, _, _) => { }, singleFile: true);
    }

    /// <summary>Scans a single item again (after it was changed).</summary>
    public Task<ItemHits?> RescanAsync(ItemRef item, CancellationToken ct = default) => Task.Run(() =>
    {
        var doc = LoadDocument(item, ct);
        if (doc is null) return null;
        var hits = Scan(item, doc, (l, m, i) => AddLog(null, l, m, i), ct);
        return hits;
    }, ct);

    /// <summary>Replaces exactly one hit (if it is still there) and returns the item's refreshed hits.</summary>
    public Task<ReplaceOneResult> ReplaceOneAsync(Hit hit, CancellationToken ct = default) => Task.Run(() =>
    {
        BeginRecording($"Replace in {hit.Item.FileName} (line {hit.Line})");
        try { return ReplaceOne(hit, ct); }
        finally { EndRecording(); }
    }, ct);

    private ReplaceOneResult ReplaceOne(Hit hit, CancellationToken ct)
    {
        var item = hit.Item;
        var bytes = ReadItemBytes(item, ct) ?? throw new FileNotFoundException("The file is no longer available.");
        var doc = DecodeChecked(bytes, item, (_, _, _) => { }, singleFile: true) ?? throw new InvalidDataException("The file can no longer be read.");
        var matcher = _matchers.FirstOrDefault(m => m.PairIndex == hit.PairIndex) ?? throw new InvalidOperationException("Rule not found.");
        var edits = EditApplier.Normalize(matcher.FindEdits(doc.Text, ct));
        var edit = edits.FirstOrDefault(e => e.Start == hit.Start && e.Original == hit.MatchText);
        if (edit == default)
        {
            var refreshed = Scan(item, doc, (_, _, _) => { }, ct);
            return new ReplaceOneResult(false, "That match is no longer in the file – results refreshed.", refreshed);
        }

        var newText = EditApplier.Apply(doc.Text, new[] { edit });
        byte[] newBytes;
        try { newBytes = doc.Encode(newText); }
        catch (EncoderFallbackException)
        {
            return new ReplaceOneResult(false, $"The replacement contains characters that {doc.EncodingLabel} cannot store – nothing was changed.", null);
        }

        string writtenTo;
        if (item.EntryPath is null)
        {
            writtenTo = WriteFile(item.ContainerPath, newBytes);
        }
        else
        {
            using var handler = ArchiveHandlers.Open(EffectivePath(item.ContainerPath), Spec.SevenZipPath, Spec.RarPath);
            if (!handler.CanWrite) throw new NotSupportedException(handler.WriteUnavailableReason);
            writtenTo = PrepareArchiveForWrite(item.ContainerPath);
            handler.Commit(writtenTo, new Dictionary<string, byte[]> { [item.EntryPath] = newBytes }, Spec.PreserveTimestamps, ct);
        }
        AddLog(null, LogLevel.Success, $"Replaced 1 match at line {hit.Line}, column {hit.Column}.", item);

        var reloaded = LoadDocument(item, ct);
        var after = reloaded is null ? null : Scan(item, reloaded, (_, _, _) => { }, ct);
        return new ReplaceOneResult(true, $"Replaced in {Path.GetFileName(writtenTo)}.", after);
    }

    // ============================================================================================
    // Files, output and backups
    // ============================================================================================

    private IEnumerable<string> EnumerateFiles(CancellationToken ct)
    {
        if (Kind == TargetKind.File)
        {
            yield return RootPath;
            yield break;
        }

        var stack = new Stack<string>();
        stack.Push(RootPath);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(dir);
                dirs = Spec.Recurse ? Directory.GetDirectories(dir) : Array.Empty<string>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AddLog(null, LogLevel.Warning, $"Cannot list folder '{dir}': {ex.Message}");
                continue;
            }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                if (!Spec.IncludeHidden)
                {
                    var attr = File.GetAttributes(f);
                    if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                }
                if (Filter.IsMatch(Path.GetRelativePath(RootPath, f))) yield return f;
            }
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (var i = dirs.Length - 1; i >= 0; i--)
            {
                var d = dirs[i];
                var attr = File.GetAttributes(d);
                if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                if (!Spec.IncludeHidden && (attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (IsInside(d, OutputRoot) || IsInside(d, _folderBackupRoot)) continue;
                if (Filter.IsDirectoryExcluded(Path.GetRelativePath(RootPath, d))) continue;
                stack.Push(d);
            }
        }
    }

    private ItemRef ItemFor(string file) =>
        new(file, null, Kind == TargetKind.Folder ? Path.GetRelativePath(RootPath, file) : Path.GetFileName(file));

    private TextDocument? LoadFile(string file, ItemRef item, Action<LogLevel, string, ItemRef?> log)
    {
        var path = EffectivePath(file);
        var length = new FileInfo(path).Length;
        if (Spec.MaxFileSizeBytes > 0 && length > Spec.MaxFileSizeBytes)
        {
            log(LogLevel.Warning, $"Skipped (larger than {Spec.MaxFileSizeBytes / 1048576} MB).", item);
            return null;
        }
        return DecodeChecked(ReadAllBytesShared(path), item, log, singleFile: Kind == TargetKind.File);
    }

    private TextDocument? DecodeChecked(byte[] bytes, ItemRef item, Action<LogLevel, string, ItemRef?> log, bool singleFile)
    {
        if (!singleFile && !Spec.IncludeBinary && string.IsNullOrEmpty(Spec.ForcedEncoding) && TextDocument.LooksBinary(bytes))
            return null; // silently skip binaries in bulk mode
        try
        {
            return TextDocument.Decode(bytes, Spec.ForcedEncoding);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NotSupportedException)
        {
            log(LogLevel.Warning, $"Skipped: {ex.Message}", item);
            return null;
        }
    }

    private byte[]? ReadItemBytes(ItemRef item, CancellationToken ct)
    {
        if (item.EntryPath is null) return ReadAllBytesShared(EffectivePath(item.ContainerPath));
        using var handler = ArchiveHandlers.Open(EffectivePath(item.ContainerPath), Spec.SevenZipPath, Spec.RarPath);
        byte[]? result = null;
        handler.ReadEntries(new HashSet<string>(StringComparer.Ordinal) { item.EntryPath }, (_, b) => result = b, ct);
        return result;
    }

    private static byte[] ReadAllBytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        var buf = new byte[fs.Length];
        fs.ReadExactly(buf);
        return buf;
    }

    private string EffectivePath(string original)
    {
        lock (_gate) return _effective.TryGetValue(original, out var p) && File.Exists(p) ? p : original;   // an undone output copy falls back to the original
    }

    /// <summary>Writes new bytes for a file (in place with backup, or to the output location). Returns the path written.</summary>
    private string WriteFile(string original, byte[] bytes)
    {
        if (OutputRoot is not null)
        {
            var dest = MapOutput(original);
            _recorder?.Capture(dest);
            SafeFile.WriteNew(dest, bytes, original, Spec.PreserveTimestamps);
            lock (_gate) _effective[original] = dest;
            return dest;
        }
        EnsureBackup(original);
        _recorder?.Capture(original);
        SafeFile.OverwriteInPlace(original, bytes, Spec.PreserveTimestamps);
        return original;
    }

    /// <summary>Makes sure the archive that will be written exists (output copy) or is backed up. Returns the path to write.</summary>
    private string PrepareArchiveForWrite(string archive)
    {
        if (OutputRoot is not null)
        {
            lock (_gate)
            {
                if (_effective.TryGetValue(archive, out var existing) && File.Exists(existing)) { _recorder?.Capture(existing); return existing; }
                var dest = MapOutput(archive);
                _recorder?.Capture(dest);
                SafeFile.CopyWithMetadata(archive, dest, overwrite: true);
                _effective[archive] = dest;
                return dest;
            }
        }
        EnsureBackup(archive);
        _recorder?.Capture(archive);
        return archive;
    }

    private string MapOutput(string original)
    {
        var root = OutputRoot!;
        if (Kind == TargetKind.Folder) return Path.Combine(root, Path.GetRelativePath(RootPath, original));
        var isDir = Directory.Exists(root) || root.EndsWith('\\') || root.EndsWith('/');
        return isDir ? Path.Combine(root, Path.GetFileName(original)) : root;
    }

    private void EnsureBackup(string original)
    {
        if (Spec.Backup == BackupMode.None) return;
        lock (_gate)
        {
            if (_backedUp.Contains(original)) return;
            if (Kind == TargetKind.Folder)
            {
                _folderBackupRoot ??= UniqueSibling(RootPath.TrimEnd('\\', '/') + "_backup", isDir: true);
                if (Spec.Backup == BackupMode.Full)
                {
                    if (!_fullBackupDone)
                    {
                        var n = SafeFile.CopyDirectory(RootPath, _folderBackupRoot);
                        _fullBackupDone = true;
                        _backups.Add(_folderBackupRoot);
                        AddLog(null, LogLevel.Info, $"Full backup of {n:N0} file(s) created: {_folderBackupRoot}");
                    }
                }
                else
                {
                    var dest = Path.Combine(_folderBackupRoot, Path.GetRelativePath(RootPath, original));
                    SafeFile.CopyWithMetadata(original, dest, overwrite: true);
                    if (!_backups.Contains(_folderBackupRoot)) _backups.Add(_folderBackupRoot);
                }
            }
            else
            {
                var dest = UniqueSibling(Path.Combine(Path.GetDirectoryName(original)!, BackupFileName(original)), isDir: false);
                SafeFile.CopyWithMetadata(original, dest);
                _backups.Add(dest);
                AddLog(null, LogLevel.Info, $"Backup created: {dest}");
            }
            _backedUp.Add(original);
        }
    }

    private static readonly string[] CompoundExtensions = { ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst", ".tar.lz" };

    /// <summary>The backup name for a file: web.config → web_backup.config, site.tar.gz → site_backup.tar.gz.</summary>
    public static string BackupFileName(string path)
    {
        var file = Path.GetFileName(path);
        var ext = CompoundExtensions.FirstOrDefault(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase) && file.Length > e.Length)
                  ?? Path.GetExtension(file);
        if (ext.Length == file.Length) ext = string.Empty;          // ".gitignore" → ".gitignore_backup"
        return file[..^ext.Length] + "_backup" + file[^ext.Length..];
    }

    private static string UniqueSibling(string path, bool isDir)
    {
        bool Exists(string p) => isDir ? Directory.Exists(p) || File.Exists(p) : File.Exists(p) || Directory.Exists(p);
        if (!Exists(path)) return path;
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var candidate = isDir
            ? $"{path}_{stamp}"
            : Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}_{stamp}{Path.GetExtension(path)}");
        var i = 2;
        var baseCandidate = candidate;
        while (Exists(candidate))
            candidate = isDir ? $"{baseCandidate}_{i++}" : Path.Combine(Path.GetDirectoryName(baseCandidate)!, $"{Path.GetFileNameWithoutExtension(baseCandidate)}_{i++}{Path.GetExtension(baseCandidate)}");
        return candidate;
    }

    private static bool IsInside(string path, string? root)
    {
        if (root is null) return false;
        var r = root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return (path.TrimEnd('\\', '/') + Path.DirectorySeparatorChar).StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    private void AddLog(List<LogEntry>? into, LogLevel level, string message, ItemRef? item = null)
    {
        var entry = new LogEntry(DateTime.Now, level, message, item);
        if (into is not null) lock (into) into.Add(entry);
        Logged?.Invoke(entry);
    }
}
