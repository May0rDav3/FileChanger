using System.Text;
using System.Text.RegularExpressions;
using Dv3.FileChanger.Core.Models;
using Dv3.FileChanger.Core.Text;

namespace Dv3.FileChanger.Core.Matching;

/// <summary>One change: replace <see cref="Length"/> characters at <see cref="Start"/> with <see cref="Replacement"/>.</summary>
public readonly record struct TextEdit(int Start, int Length, string Original, string Replacement)
{
    public int End => Start + Length;
}

/// <summary>A compiled pair that can locate its matches in a text.</summary>
public interface IRuleMatcher
{
    int PairIndex { get; }
    IReadOnlyList<TextEdit> FindEdits(string text, CancellationToken ct = default);
}

/// <summary>Raised when a pair cannot be compiled (bad regex, bad escape, bad XPath...).</summary>
public sealed class RuleCompileException(int pairIndex, string message) : Exception(message)
{
    public int PairIndex { get; } = pairIndex;
}

/// <summary>Raised when a matcher cannot process a specific document (e.g. XPath on a non-XML file).</summary>
public sealed class DocumentNotApplicableException(string message, bool isExpected = false) : Exception(message)
{
    /// <summary>True for routine skips (e.g. a non-XML file in XPath mode) that are not worth a warning.</summary>
    public bool IsExpected { get; } = isExpected;
}

public static class MatcherFactory
{
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Compiles every enabled pair of the list. Throws <see cref="RuleCompileException"/> on the first invalid pair.</summary>
    public static IReadOnlyList<IRuleMatcher> Compile(RuleList list)
    {
        var result = new List<IRuleMatcher>();
        foreach (var (index, pair) in list.ActivePairs())
            result.Add(Compile(list.Mode, list.Options, pair, index));
        return result;
    }

    /// <summary>Validates one pair; returns null when it is fine, otherwise a readable error.</summary>
    public static string? Validate(ReplaceMode mode, RuleOptions options, RulePair pair)
    {
        if (string.IsNullOrEmpty(pair.Find)) return null;
        try
        {
            Compile(mode, options, pair, 0);
            return null;
        }
        catch (RuleCompileException ex) { return ex.Message; }
    }

    public static IRuleMatcher Compile(ReplaceMode mode, RuleOptions options, RulePair pair, int index)
    {
        try
        {
            switch (mode)
            {
                case ReplaceMode.Standard:
                    return Literal(pair.Find, pair.Replace, options, index);
                case ReplaceMode.Extended:
                    return Literal(EscapeSequences.Unescape(pair.Find), EscapeSequences.Unescape(pair.Replace), options, index);
                case ReplaceMode.Regex:
                    {
                        var pattern = options.WholeWord ? $@"(?<![\w])(?:{pair.Find})(?![\w])" : pair.Find;
                        var regex = new Regex(pattern, RegexOptionsFor(options), RegexTimeout);
                        var replacement = options.RegexReplacementEscapes ? EscapeSequences.UnescapeSimple(pair.Replace) : pair.Replace;
                        return new RegexRuleMatcher(index, regex, replacement, literal: false);
                    }
                case ReplaceMode.XPath:
                    return new XPathRuleMatcher(index, pair.Find, pair.Replace);
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode));
            }
        }
        catch (RegexParseException ex)
        {
            throw new RuleCompileException(index, $"Pair {index + 1}: invalid regular expression – {ex.Error} at position {ex.Offset}.");
        }
        catch (ArgumentException ex) when (ex is not ArgumentOutOfRangeException)
        {
            throw new RuleCompileException(index, $"Pair {index + 1}: {ex.Message}");
        }
        catch (FormatException ex)
        {
            throw new RuleCompileException(index, $"Pair {index + 1}: {ex.Message}");
        }
        catch (System.Xml.XPath.XPathException ex)
        {
            throw new RuleCompileException(index, $"Pair {index + 1}: invalid XPath – {ex.Message}");
        }
    }

    private static IRuleMatcher Literal(string find, string replace, RuleOptions options, int index)
    {
        if (find.Length == 0) throw new FormatException("the Find text is empty.");
        var pattern = Regex.Escape(find);
        if (options.WholeWord) pattern = $@"(?<![\w]){pattern}(?![\w])";
        var flags = RegexOptions.CultureInvariant | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
        return new RegexRuleMatcher(index, new Regex(pattern, flags, RegexTimeout), replace, literal: true);
    }

    private static RegexOptions RegexOptionsFor(RuleOptions o)
    {
        var flags = RegexOptions.CultureInvariant;
        if (!o.MatchCase) flags |= RegexOptions.IgnoreCase;
        if (o.Multiline) flags |= RegexOptions.Multiline;
        if (o.DotMatchesNewline) flags |= RegexOptions.Singleline;
        return flags;
    }
}

internal sealed class RegexRuleMatcher(int pairIndex, Regex regex, string replacement, bool literal) : IRuleMatcher
{
    public int PairIndex { get; } = pairIndex;

    public IReadOnlyList<TextEdit> FindEdits(string text, CancellationToken ct = default)
    {
        var list = new List<TextEdit>();
        try
        {
            var m = regex.Match(text);
            var n = 0;
            while (m.Success)
            {
                if ((++n & 1023) == 0) ct.ThrowIfCancellationRequested();
                list.Add(new TextEdit(m.Index, m.Length, m.Value, literal ? replacement : m.Result(replacement)));
                m = m.NextMatch();
            }
        }
        catch (RegexMatchTimeoutException)
        {
            throw new DocumentNotApplicableException(
                $"Pair {PairIndex + 1}: the regular expression took too long on this file (catastrophic backtracking?).");
        }
        return list;
    }
}

/// <summary>Applies non-overlapping edits to a text.</summary>
public static class EditApplier
{
    /// <summary>Sorts, drops overlapping edits (first wins) and returns the edits that will really be applied.</summary>
    public static List<TextEdit> Normalize(IEnumerable<TextEdit> edits)
    {
        var sorted = edits.OrderBy(e => e.Start).ThenByDescending(e => e.Length).ToList();
        var result = new List<TextEdit>(sorted.Count);
        var lastEnd = -1;
        foreach (var e in sorted)
        {
            if (e.Start < lastEnd) continue;
            // Two zero-length edits at the same place: keep one.
            if (e.Length == 0 && result.Count > 0 && result[^1].Start == e.Start && result[^1].Length == 0) continue;
            result.Add(e);
            lastEnd = e.End;
        }
        return result;
    }

    public static string Apply(string text, IReadOnlyList<TextEdit> normalized)
    {
        if (normalized.Count == 0) return text;
        var sb = new StringBuilder(text.Length + 64);
        var pos = 0;
        foreach (var e in normalized)
        {
            sb.Append(text, pos, e.Start - pos);
            sb.Append(e.Replacement);
            pos = e.End;
        }
        sb.Append(text, pos, text.Length - pos);
        return sb.ToString();
    }

    /// <summary>Runs every matcher in order, each on the output of the previous one.</summary>
    public static (string Text, int Count) ApplyAll(string text, IReadOnlyList<IRuleMatcher> matchers, CancellationToken ct)
    {
        var count = 0;
        foreach (var m in matchers)
        {
            ct.ThrowIfCancellationRequested();
            var edits = Normalize(m.FindEdits(text, ct));
            var changed = edits.Where(e => !string.Equals(e.Original, e.Replacement, StringComparison.Ordinal)).ToList();
            if (changed.Count == 0) continue;
            text = Apply(text, changed);
            count += changed.Count;
        }
        return (text, count);
    }
}

/// <summary>Fast offset → line / column lookup.</summary>
public sealed class LineIndex
{
    private readonly List<int> _starts = new() { 0 };
    private readonly string _text;

    public LineIndex(string text)
    {
        _text = text;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                _starts.Add(i + 1);
            }
            else if (c == '\n') _starts.Add(i + 1);
        }
    }

    public int LineCount => _starts.Count;

    /// <summary>1-based line number for an offset.</summary>
    public int LineOf(int offset)
    {
        var idx = _starts.BinarySearch(offset);
        return idx >= 0 ? idx + 1 : ~idx;
    }

    public int LineStart(int line) => _starts[Math.Clamp(line - 1, 0, _starts.Count - 1)];

    /// <summary>Offset of a 1-based line / column pair.</summary>
    public int OffsetOf(int line, int column) => LineStart(line) + column - 1;

    public string LineText(int line)
    {
        var start = LineStart(line);
        var end = line < _starts.Count ? _starts[line] : _text.Length;
        while (end > start && (_text[end - 1] == '\n' || _text[end - 1] == '\r')) end--;
        return _text.Substring(start, end - start);
    }
}
