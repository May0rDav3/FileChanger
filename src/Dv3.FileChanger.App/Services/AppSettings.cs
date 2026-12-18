using System.IO;
using System.Text.Json;
using Dv3.FileChanger.Core.Models;
using Dv3.FileChanger.Core.Storage;

namespace Dv3.FileChanger.App.Services;

/// <summary>User preferences, stored in %APPDATA%\Dv3FileChanger\settings.json.</summary>
public sealed class AppSettings
{
    public string? TargetPath { get; set; }
    public TargetKind TargetKind { get; set; } = TargetKind.File;
    public string Include { get; set; } = "*.*";
    public string Exclude { get; set; } = string.Empty;
    public bool Recurse { get; set; } = true;
    public bool UseOutput { get; set; }
    public string? OutputPath { get; set; }
    public bool CopyUnchanged { get; set; }
    public BackupMode Backup { get; set; } = BackupMode.Changed;
    public bool PreserveTimestamps { get; set; } = true;
    public bool IncludeBinary { get; set; }
    public bool IncludeHidden { get; set; }
    public string? ForcedEncoding { get; set; }
    public int MaxFileSizeMb { get; set; } = 512;
    public string? SevenZipPath { get; set; }
    public string? RarPath { get; set; }
    public bool ConfirmReplaceAll { get; set; } = true;
    public bool ShowWelcome { get; set; } = true;
    public bool ShowReplacementPreview { get; set; } = true;
    public string? LastListPath { get; set; }
    public List<string> RecentTargets { get; set; } = new();

    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1480;
    public double WindowHeight { get; set; } = 920;
    public bool WindowMaximized { get; set; }

    private static string FilePath => Path.Combine(AppPaths.DataFolder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), RuleListStore.Json) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, RuleListStore.Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void AddRecentTarget(string path)
    {
        RecentTargets.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentTargets.Insert(0, path);
        if (RecentTargets.Count > 12) RecentTargets.RemoveRange(12, RecentTargets.Count - 12);
    }
}
