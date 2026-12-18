using System.Collections.Concurrent;
using System.Security.Cryptography;
using Dv3.FileChanger.Core.IO;

namespace Dv3.FileChanger.Core.Engine;

/// <summary>One file touched by an operation: where its original bytes were saved (null = the file did not exist before).</summary>
public sealed record UndoFile(string Path, string? Snapshot, string? AfterHash);

/// <summary>One undoable operation (a Replace All or a single Replace).</summary>
public sealed class UndoStep
{
    internal UndoStep(string description, IReadOnlyList<UndoFile> files)
    {
        Description = description;
        Files = files;
        Time = DateTime.Now;
    }

    public string Description { get; }
    public DateTime Time { get; }
    public IReadOnlyList<UndoFile> Files { get; }
    public override string ToString() => $"{Description} ({Files.Count} file(s), {Time:HH:mm:ss})";
}

public sealed record UndoResult(UndoStep Step, int Restored, int Removed, IReadOnlyList<string> Conflicts, IReadOnlyList<string> Errors)
{
    public bool Blocked => Conflicts.Count > 0 && Restored == 0 && Removed == 0;
}

/// <summary>
/// Remembers the original bytes of every file an operation writes so it can be put back exactly – independent of the
/// backup setting. Snapshots live in a private temp folder and are deleted when the journal is disposed or the step
/// falls off the end of the history.
/// </summary>
public sealed class UndoJournal : IDisposable
{
    private readonly object _gate = new();
    private readonly List<UndoStep> _steps = new();
    private readonly string _store;
    private int _counter;

    public UndoJournal(int maxSteps = 25, string? storeRoot = null)
    {
        MaxSteps = Math.Max(1, maxSteps);
        _store = storeRoot ?? Path.Combine(Path.GetTempPath(), "Dv3FileChanger", "undo", Guid.NewGuid().ToString("N"));
    }

    public int MaxSteps { get; }
    public event Action? Changed;

    public bool CanUndo { get { lock (_gate) return _steps.Count > 0; } }
    public UndoStep? Last { get { lock (_gate) return _steps.Count > 0 ? _steps[^1] : null; } }
    public IReadOnlyList<UndoStep> Steps { get { lock (_gate) return _steps.ToList(); } }

    /// <summary>Starts recording an operation. Call <see cref="Recorder.Complete"/> when it has finished (also after errors).</summary>
    public Recorder Begin(string description) => new(this, description);

    /// <summary>
    /// Undoes the most recent operation. Files changed again since then are reported as conflicts and – unless
    /// <paramref name="force"/> is set – nothing is restored, so later edits are never overwritten by surprise.
    /// </summary>
    public Task<UndoResult?> UndoAsync(bool force = false, CancellationToken ct = default) => Task.Run(() =>
    {
        UndoStep? step;
        lock (_gate) step = _steps.Count > 0 ? _steps[^1] : null;
        if (step is null) return null;

        var conflicts = step.Files.Where(f => !string.Equals(HashOf(f.Path), f.AfterHash, StringComparison.Ordinal)).Select(f => f.Path).ToList();
        if (conflicts.Count > 0 && !force) return new UndoResult(step, 0, 0, conflicts, Array.Empty<string>());

        int restored = 0, removed = 0;
        var errors = new List<string>();
        foreach (var f in step.Files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (f.Snapshot is null)
                {
                    if (File.Exists(f.Path)) { File.Delete(f.Path); removed++; }
                    continue;
                }
                if (File.Exists(f.Path))
                {
                    SafeFile.OverwriteInPlaceFrom(f.Path, f.Snapshot, preserveTimestamps: false);
                    File.SetLastWriteTimeUtc(f.Path, File.GetLastWriteTimeUtc(f.Snapshot));
                }
                else
                {
                    SafeFile.CopyWithMetadata(f.Snapshot, f.Path);
                }
                restored++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{f.Path}: {ex.Message}");
            }
        }

        if (errors.Count == 0)
        {
            lock (_gate) _steps.Remove(step);
            DeleteSnapshots(step);
            Changed?.Invoke();
        }
        return new UndoResult(step, restored, removed, conflicts, errors);
    }, ct);

    /// <summary>Forgets all history and deletes the snapshots.</summary>
    public void Clear()
    {
        List<UndoStep> all;
        lock (_gate) { all = _steps.ToList(); _steps.Clear(); }
        foreach (var s in all) DeleteSnapshots(s);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate) _steps.Clear();
        try { if (Directory.Exists(_store)) Directory.Delete(_store, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void Push(UndoStep step)
    {
        List<UndoStep> dropped = new();
        lock (_gate)
        {
            _steps.Add(step);
            while (_steps.Count > MaxSteps) { dropped.Add(_steps[0]); _steps.RemoveAt(0); }
        }
        foreach (var d in dropped) DeleteSnapshots(d);
        Changed?.Invoke();
    }

    private string NextSnapshotPath()
    {
        Directory.CreateDirectory(_store);
        return Path.Combine(_store, Interlocked.Increment(ref _counter).ToString("D6") + ".snap");
    }

    private static void DeleteSnapshots(UndoStep step)
    {
        foreach (var f in step.Files)
            if (f.Snapshot is not null)
                try { File.Delete(f.Snapshot); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    internal static string? HashOf(string path)
    {
        if (!File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>Collects the files one operation is about to write.</summary>
    public sealed class Recorder
    {
        private readonly UndoJournal _journal;
        private readonly string _description;
        private readonly ConcurrentDictionary<string, Lazy<string?>> _files = new(StringComparer.OrdinalIgnoreCase);
        private bool _completed;

        internal Recorder(UndoJournal journal, string description)
        {
            _journal = journal;
            _description = description;
        }

        /// <summary>Saves the current content of <paramref name="path"/> (once per operation) before it is written.</summary>
        public void Capture(string path)
        {
            var full = Path.GetFullPath(path);
            _ = _files.GetOrAdd(full, p => new Lazy<string?>(() =>
            {
                if (!File.Exists(p)) return null;
                var snap = _journal.NextSnapshotPath();
                SafeFile.CopyWithMetadata(p, snap, overwrite: true);
                return snap;
            }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }

        /// <summary>Records the state after the operation and adds it to the history (if anything was written).</summary>
        public UndoStep? Complete()
        {
            if (_completed) return null;
            _completed = true;
            var files = new List<UndoFile>();
            foreach (var (path, snap) in _files.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
            {
                var after = HashOf(path);
                var before = snap.Value;
                // Nothing actually changed (e.g. the write failed) – no need to keep it.
                if (before is not null && after is not null && HashOf(before) == after) { File.Delete(before); continue; }
                if (before is null && after is null) continue;
                files.Add(new UndoFile(path, before, after));
            }
            if (files.Count == 0) return null;
            var step = new UndoStep(_description, files);
            _journal.Push(step);
            return step;
        }
    }
}
