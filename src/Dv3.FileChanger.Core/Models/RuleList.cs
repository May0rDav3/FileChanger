using System.Text.Json.Serialization;

namespace Dv3.FileChanger.Core.Models;

/// <summary>The four find &amp; replace engines.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReplaceMode
{
    /// <summary>Plain literal text.</summary>
    Standard,
    /// <summary>Literal text with escape sequences (\n, \r, \t, \0, \xHH, \uHHHH, \oNNN, \dNNN, \bNNNNNNNN, \\).</summary>
    Extended,
    /// <summary>XPath expression selecting XML nodes whose value is replaced.</summary>
    XPath,
    /// <summary>.NET regular expressions with $1 / ${name} substitutions.</summary>
    Regex,
}

/// <summary>Matching options that apply to every pair of a list.</summary>
public sealed class RuleOptions
{
    /// <summary>Case-sensitive matching (Standard, Extended, Regex).</summary>
    public bool MatchCase { get; set; } = true;

    /// <summary>Only match whole words (Standard, Extended, Regex).</summary>
    public bool WholeWord { get; set; }

    /// <summary>Regex: ^ and $ match at line breaks.</summary>
    public bool Multiline { get; set; } = true;

    /// <summary>Regex: . also matches line breaks.</summary>
    public bool DotMatchesNewline { get; set; }

    /// <summary>Regex: \n, \r, \t, \0 and \\ in the replacement are turned into the real characters.</summary>
    public bool RegexReplacementEscapes { get; set; } = true;

    public RuleOptions Clone() => (RuleOptions)MemberwiseClone();
}

/// <summary>One "find this" / "replace with that" pair.</summary>
public sealed class RulePair
{
    public bool Enabled { get; set; } = true;
    public string Find { get; set; } = string.Empty;
    public string Replace { get; set; } = string.Empty;
    public string? Note { get; set; }

    public RulePair() { }

    public RulePair(string find, string replace, string? note = null)
    {
        Find = find;
        Replace = replace;
        Note = note;
    }

    public RulePair Clone() => (RulePair)MemberwiseClone();
}

/// <summary>A saved, reusable list of find &amp; replace pairs together with the engine they use.</summary>
public sealed class RuleList
{
    public const string FileExtension = ".dv3fr";
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public string Name { get; set; } = "Untitled list";
    public string? Description { get; set; }
    public ReplaceMode Mode { get; set; } = ReplaceMode.Standard;
    public RuleOptions Options { get; set; } = new();
    public List<RulePair> Pairs { get; set; } = new();

    /// <summary>Optional target defaults remembered with the list (used by the UI when the list is selected).</summary>
    public ListDefaults? Defaults { get; set; }

    public DateTime? Created { get; set; }
    public DateTime? Modified { get; set; }

    public IEnumerable<(int Index, RulePair Pair)> ActivePairs() =>
        Pairs.Select((p, i) => (i, p)).Where(t => t.p.Enabled && !string.IsNullOrEmpty(t.p.Find));

    public RuleList Clone() => new()
    {
        FormatVersion = FormatVersion,
        Name = Name,
        Description = Description,
        Mode = Mode,
        Options = Options.Clone(),
        Pairs = Pairs.Select(p => p.Clone()).ToList(),
        Defaults = Defaults?.Clone(),
        Created = Created,
        Modified = Modified,
    };
}

/// <summary>Filter settings that can optionally travel with a list.</summary>
public sealed class ListDefaults
{
    public string? Include { get; set; }
    public string? Exclude { get; set; }
    public bool? Recurse { get; set; }

    public ListDefaults Clone() => (ListDefaults)MemberwiseClone();
}
