using Dv3.FileChanger.Core.Engine;
using Dv3.FileChanger.Core.Models;

namespace Dv3.FileChanger.Tests;

/// <summary>A temporary folder that is deleted afterwards.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dv3fc-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string relative, byte[] content)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllBytes(full, content);
        return full;
    }

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

internal static class Rules
{
    public static RuleList Of(ReplaceMode mode, params (string Find, string Replace)[] pairs) => new()
    {
        Mode = mode,
        Pairs = pairs.Select(p => new RulePair(p.Find, p.Replace)).ToList(),
    };

    public static async Task<ReplaceReport> ReplaceAll(JobSpec spec, RuleList rules) =>
        await new ChangeSession(spec, rules).ReplaceAllAsync();

    public static async Task<FindReport> FindAll(JobSpec spec, RuleList rules) =>
        await new ChangeSession(spec, rules).FindAllAsync();
}
