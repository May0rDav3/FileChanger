using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dv3.FileChanger.Core.Models;

namespace Dv3.FileChanger.Core.Storage;

/// <summary>Reads and writes <c>.dv3fr</c> list files (indented JSON, UTF-8).</summary>
public static class RuleListStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static RuleList Load(string path)
    {
        var json = File.ReadAllText(path);
        var list = JsonSerializer.Deserialize<RuleList>(json, Json) ?? throw new InvalidDataException("The list file is empty.");
        if (list.FormatVersion > RuleList.CurrentFormatVersion)
            throw new InvalidDataException($"This list was saved by a newer version of Dv3 FileChanger (format {list.FormatVersion}).");
        list.Options ??= new RuleOptions();
        list.Pairs ??= new List<RulePair>();
        if (string.IsNullOrWhiteSpace(list.Name)) list.Name = Path.GetFileNameWithoutExtension(path);
        return list;
    }

    public static void Save(RuleList list, string path)
    {
        list.FormatVersion = RuleList.CurrentFormatVersion;
        list.Created ??= DateTime.Now;
        list.Modified = DateTime.Now;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, Json));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>A list the user saved or loaded before, shown under Tools › Find &amp; Replace.</summary>
public sealed class LibraryEntry
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public ReplaceMode Mode { get; set; }
    public int PairCount { get; set; }
    public DateTime LastUsed { get; set; }

    [JsonIgnore] public bool Exists => File.Exists(Path);
}

/// <summary>The per-user library of known list files (%APPDATA%\Dv3FileChanger\library.json).</summary>
public sealed class ListLibrary
{
    private readonly string _file;

    public ListLibrary(string? folder = null)
    {
        Folder = folder ?? AppPaths.DataFolder;
        _file = System.IO.Path.Combine(Folder, "library.json");
        Load();
    }

    public string Folder { get; }
    public List<LibraryEntry> Entries { get; private set; } = new();

    private void Load()
    {
        try
        {
            if (File.Exists(_file))
                Entries = JsonSerializer.Deserialize<List<LibraryEntry>>(File.ReadAllText(_file), RuleListStore.Json) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException) { Entries = new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(_file, JsonSerializer.Serialize(Entries, RuleListStore.Json));
    }

    /// <summary>Adds or refreshes a list in the library and moves it to the top.</summary>
    public void Register(string path, RuleList list)
    {
        var full = System.IO.Path.GetFullPath(path);
        Entries.RemoveAll(e => string.Equals(e.Path, full, StringComparison.OrdinalIgnoreCase));
        Entries.Insert(0, new LibraryEntry
        {
            Path = full,
            Name = list.Name,
            Mode = list.Mode,
            PairCount = list.Pairs.Count,
            LastUsed = DateTime.Now,
        });
        Save();
    }

    public void Remove(string path)
    {
        Entries.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    /// <summary>Finds a list by file path or by (case-insensitive) name.</summary>
    public LibraryEntry? Find(string pathOrName) =>
        Entries.FirstOrDefault(e => string.Equals(e.Path, pathOrName, StringComparison.OrdinalIgnoreCase))
        ?? Entries.FirstOrDefault(e => string.Equals(e.Name, pathOrName, StringComparison.OrdinalIgnoreCase));
}

public static class AppPaths
{
    public static string DataFolder =>
        Environment.GetEnvironmentVariable("DV3_FILECHANGER_HOME") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dv3FileChanger");

    public static string DefaultListsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Dv3 FileChanger", "Lists");
}
