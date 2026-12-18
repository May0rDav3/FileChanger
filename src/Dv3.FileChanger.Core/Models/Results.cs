namespace Dv3.FileChanger.Core.Models;

/// <summary>Identifies something that can be searched: a file on disk, or an entry inside an archive.</summary>
public sealed record ItemRef(string ContainerPath, string? EntryPath, string RelativeDisplay)
{
    public bool IsArchiveEntry => EntryPath is not null;

    public string Display => EntryPath is null ? ContainerPath : $"{ContainerPath} » {EntryPath}";

    public string FileName => Path.GetFileName((EntryPath ?? ContainerPath).Replace('\\', '/').TrimEnd('/').Split('/').Last());

    public override string ToString() => Display;
}

/// <summary>A single match of one pair inside one item.</summary>
public sealed class Hit
{
    public required ItemRef Item { get; init; }
    public required int PairIndex { get; init; }
    public required int Start { get; init; }
    public required int Length { get; init; }
    public required int Line { get; init; }
    public required int Column { get; init; }
    public required string MatchText { get; init; }
    public required string ReplacementText { get; init; }
    public required string LineText { get; init; }

    /// <summary>Offset of the match inside <see cref="LineText"/> (for highlighting).</summary>
    public int LineOffset { get; init; }
}

/// <summary>Information about how a file was decoded.</summary>
public sealed record TextInfo(string EncodingLabel, string LineEndings, bool IsBinary, long ByteLength);

/// <summary>All hits for one item.</summary>
public sealed class ItemHits
{
    public required ItemRef Item { get; init; }
    public required TextInfo Info { get; init; }
    public List<Hit> Hits { get; } = new();
}

public enum LogLevel { Info, Success, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message, ItemRef? Item = null);

/// <summary>Progress notifications while a job runs.</summary>
public sealed record ProgressInfo(int Done, int Total, string? Current);

/// <summary>Result of a Find All run.</summary>
public sealed class FindReport
{
    public List<ItemHits> Items { get; } = new();
    public List<LogEntry> Log { get; } = new();
    public int ItemsScanned { get; set; }
    public int ItemsSkipped { get; set; }
    public TimeSpan Elapsed { get; set; }
    public bool Cancelled { get; set; }
    public int TotalHits => Items.Sum(i => i.Hits.Count);
}

/// <summary>Outcome for one changed item.</summary>
public sealed record ChangedItem(ItemRef Item, int Replacements, string WrittenTo);

/// <summary>Result of a Replace All run.</summary>
public sealed class ReplaceReport
{
    public List<ChangedItem> Changed { get; } = new();
    public List<LogEntry> Log { get; } = new();
    public int ItemsScanned { get; set; }
    public int ItemsSkipped { get; set; }
    public int Errors { get; set; }
    public TimeSpan Elapsed { get; set; }
    public bool Cancelled { get; set; }
    public List<string> Backups { get; } = new();
    public int TotalReplacements => Changed.Sum(c => c.Replacements);
}
