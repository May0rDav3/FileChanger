using System.Text;
using System.Text.RegularExpressions;

namespace Dv3.FileChanger.Core.IO;

/// <summary>
/// Windows-style wildcard filter. Patterns are separated by ';' (or ',' / '|').
/// <list type="bullet">
/// <item>A pattern without a path separator matches the file name: <c>*.config</c>, <c>*inthefilename*.*</c>.</item>
/// <item>A pattern with a separator matches the relative path: <c>conf/*.xml</c>, <c>**/bin/*.dll</c>.</item>
/// <item><c>*.*</c> matches every file, also files without an extension (like Windows).</item>
/// </list>
/// Matching is case-insensitive.
/// </summary>
public sealed class FileFilter
{
    private readonly List<(Regex Regex, bool PathPattern)> _include;
    private readonly List<(Regex Regex, bool PathPattern)> _exclude;

    public FileFilter(string? include, string? exclude)
    {
        _include = Parse(include);
        _exclude = Parse(exclude, collectDirs: true);
    }

    public static FileFilter All { get; } = new(null, null);

    public bool IsMatch(string relativePath)
    {
        var path = relativePath.Replace('\\', '/').TrimStart('/');
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (_include.Count > 0 && !_include.Any(p => p.Regex.IsMatch(p.PathPattern ? path : name))) return false;
        if (_exclude.Any(p => p.Regex.IsMatch(p.PathPattern ? path : name))) return false;
        return true;
    }

    /// <summary>
    /// True when a folder is excluded. Folder patterns end with a slash: <c>bin/</c> skips every folder named bin,
    /// <c>src/obj/</c> skips that relative folder.
    /// </summary>
    public bool IsDirectoryExcluded(string relativeDir)
    {
        var path = relativeDir.Replace('\\', '/').Trim('/');
        if (path.Length == 0) return false;
        var name = path[(path.LastIndexOf('/') + 1)..];
        foreach (var (regex, isPath) in _dirExclude)
            if (regex.IsMatch(isPath ? path : name)) return true;
        return false;
    }

    private readonly List<(Regex Regex, bool PathPattern)> _dirExclude = new();

    private List<(Regex, bool)> Parse(string? spec, bool collectDirs = false)
    {
        var list = new List<(Regex, bool)>();
        if (string.IsNullOrWhiteSpace(spec)) return list;
        foreach (var raw in spec.Split(new[] { ';', ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pattern = raw.Trim('"');
            if (pattern.Length == 0) continue;
            if (collectDirs && (pattern.EndsWith('/') || pattern.EndsWith('\\')))
            {
                var dir = pattern.TrimEnd('/', '\\').Replace('\\', '/');
                if (dir.Length > 0)
                    _dirExclude.Add((new Regex(ToRegex(dir), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), dir.Contains('/')));
                continue;
            }
            var isPath = pattern.Contains('/') || pattern.Contains('\\');
            list.Add((new Regex(ToRegex(pattern.Replace('\\', '/')), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), isPath));
        }
        return list;
    }

    internal static string ToRegex(string glob)
    {
        if (glob is "*" or "*.*" or "**" or "**/*" or "**/*.*") return "^.*$";
        var sb = new StringBuilder("^");
        // Windows semantics: a trailing ".*" also matches names without an extension.
        var optionalExt = glob.EndsWith(".*", StringComparison.Ordinal) && glob.Length > 2;
        var body = optionalExt ? glob[..^2] : glob;
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c == '*')
            {
                if (i + 1 < body.Length && body[i + 1] == '*')
                {
                    // ** = any number of folders
                    i++;
                    if (i + 1 < body.Length && body[i + 1] == '/') { i++; sb.Append("(?:.*/)?"); }
                    else sb.Append(".*");
                }
                else sb.Append("[^/]*");
            }
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        if (optionalExt) sb.Append(@"(?:\.[^/]*)?");
        sb.Append('$');
        return sb.ToString();
    }
}
