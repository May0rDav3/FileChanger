namespace Dv3.FileChanger.Core.IO;

/// <summary>
/// How file paths compare on this platform: case-insensitive on Windows and macOS (their default
/// file systems ignore case), case-sensitive everywhere else (Linux), where Web.config and web.config
/// are two different files.
/// </summary>
public static class PathCompare
{
    public static bool IgnoreCase { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    public static StringComparison Comparison { get; } = IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static StringComparer Comparer { get; } = IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool Equal(string? a, string? b) => string.Equals(a, b, Comparison);
}
