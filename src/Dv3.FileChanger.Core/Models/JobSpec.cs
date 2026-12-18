using System.Text.Json.Serialization;

namespace Dv3.FileChanger.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TargetKind
{
    /// <summary>Work it out from the path (folder, archive by signature/extension, otherwise file).</summary>
    Auto,
    File,
    Folder,
    Archive,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupMode
{
    /// <summary>No backup is made (only allowed when explicitly requested).</summary>
    None,
    /// <summary>Only files that are actually changed are copied into the _backup location.</summary>
    Changed,
    /// <summary>A complete copy of the target is made before the first change.</summary>
    Full,
}

/// <summary>Everything that describes *where* a find / replace runs.</summary>
public sealed class JobSpec
{
    public string TargetPath { get; set; } = string.Empty;
    public TargetKind Kind { get; set; } = TargetKind.Auto;

    /// <summary>Semicolon separated wildcard patterns, e.g. "*.config;*settings*.*". Empty = everything.</summary>
    public string Include { get; set; } = "*";

    /// <summary>Semicolon separated wildcard patterns to skip.</summary>
    public string Exclude { get; set; } = string.Empty;

    /// <summary>Folder mode: include sub-folders.</summary>
    public bool Recurse { get; set; } = true;

    /// <summary>Optional output file / folder / archive. When empty the target is changed in place.</summary>
    public string? OutputPath { get; set; }

    /// <summary>Folder + output mode: also copy files that were not changed so the output is a full mirror.</summary>
    public bool CopyUnchangedToOutput { get; set; }

    /// <summary>In-place mode: how the original is backed up before it is changed.</summary>
    public BackupMode Backup { get; set; } = BackupMode.Changed;

    /// <summary>Keep the original last-modified time on changed files and archive entries.</summary>
    public bool PreserveTimestamps { get; set; } = true;

    /// <summary>Process files that look binary (contain NUL bytes). Always true for a single file target.</summary>
    public bool IncludeBinary { get; set; }

    /// <summary>Include hidden and system files when scanning folders.</summary>
    public bool IncludeHidden { get; set; }

    /// <summary>Force an encoding (e.g. "windows-1252", "utf-8") instead of auto detection.</summary>
    public string? ForcedEncoding { get; set; }

    /// <summary>Files larger than this are skipped (0 = no limit).</summary>
    public long MaxFileSizeBytes { get; set; } = 512L * 1024 * 1024;

    /// <summary>Optional path to 7z.exe (auto detected when empty).</summary>
    public string? SevenZipPath { get; set; }

    /// <summary>Optional path to WinRAR's Rar.exe (auto detected when empty).</summary>
    public string? RarPath { get; set; }

    public JobSpec Clone() => (JobSpec)MemberwiseClone();
}
