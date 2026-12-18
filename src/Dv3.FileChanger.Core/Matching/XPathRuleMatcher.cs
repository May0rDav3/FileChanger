using System.Collections;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Dv3.FileChanger.Core.Matching;

/// <summary>
/// XPath find &amp; replace that edits the raw text surgically: only the characters of the selected
/// value change, so formatting, quoting, comments, entities, the XML declaration and the encoding are untouched.
/// <list type="bullet">
/// <item>Attribute (<c>//add/@value</c>): the attribute value is replaced (escaped automatically).</item>
/// <item>Element (<c>//appSettings/add[@key='x']</c>): the inner content is replaced. Valid XML markup is inserted as-is,
/// anything else is escaped as text.</item>
/// <item>Text / CDATA / comment nodes: their content is replaced.</item>
/// </list>
/// <c>{value}</c> in the replacement is substituted with the current (raw) value. The document's default namespace is
/// available as prefix <c>ns</c>; every prefix declared in the document is registered too.
/// </summary>
internal sealed class XPathRuleMatcher : IRuleMatcher
{
    public const string ValueToken = "{value}";
    private readonly string _expression;
    private readonly string _replacement;

    public XPathRuleMatcher(int pairIndex, string expression, string replacement)
    {
        PairIndex = pairIndex;
        _expression = expression.Trim();
        _replacement = replacement;
        // Syntax check up-front (namespace prefixes are only resolved per document).
        XPathExpression.Compile(_expression);
    }

    public int PairIndex { get; }

    public IReadOnlyList<TextEdit> FindEdits(string text, CancellationToken ct = default)
    {
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreWhitespace = false,
                CheckCharacters = false,
            };
            using var sr = new StringReader(text);
            using var reader = XmlReader.Create(sr, settings);
            doc = XDocument.Load(reader, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            throw new DocumentNotApplicableException($"Skipped for XPath – not well-formed XML ({ex.Message}).", isExpected: true);
        }

        var ns = BuildNamespaces(doc);
        object result;
        try
        {
            result = doc.XPathEvaluate(_expression, ns);
        }
        catch (XPathException ex)
        {
            throw new DocumentNotApplicableException($"Pair {PairIndex + 1}: XPath error – {ex.Message}");
        }

        if (result is not IEnumerable nodes || result is string)
            throw new DocumentNotApplicableException(
                $"Pair {PairIndex + 1}: the XPath returns a value ({result}), not nodes. Select elements, attributes or text().");

        var lines = new LineIndex(text);
        var edits = new List<TextEdit>();
        foreach (var node in nodes)
        {
            ct.ThrowIfCancellationRequested();
            var edit = node switch
            {
                XAttribute a => ForAttribute(a, text, lines),
                XCData c => ForDelimited(c, text, lines, "]]>", raw: true),
                XText t => ForText(t, text, lines),
                XComment c => ForDelimited(c, text, lines, "-->", raw: true),
                XElement e => ForElement(e, text, lines),
                _ => (TextEdit?)null,
            };
            if (edit is { } ed) edits.Add(ed);
        }
        return edits;
    }

    private static IXmlNamespaceResolver BuildNamespaces(XDocument doc)
    {
        var mgr = new XmlNamespaceManager(new NameTable());
        if (doc.Root is null) return mgr;
        var defaultAssigned = false;
        foreach (var attr in doc.Root.DescendantsAndSelf().SelectMany(e => e.Attributes()).Where(a => a.IsNamespaceDeclaration))
        {
            if (attr.Name.Namespace == XNamespace.None && attr.Name.LocalName == "xmlns")
            {
                if (!defaultAssigned && !string.IsNullOrEmpty(attr.Value))
                {
                    mgr.AddNamespace("ns", attr.Value);
                    defaultAssigned = true;
                }
            }
            else if (!mgr.HasNamespace(attr.Name.LocalName) && attr.Name.LocalName != "xml")
            {
                mgr.AddNamespace(attr.Name.LocalName, attr.Value);
            }
        }
        return mgr;
    }

    private static int OffsetOf(XObject o, LineIndex lines)
    {
        var li = (IXmlLineInfo)o;
        return li.HasLineInfo() ? lines.OffsetOf(li.LineNumber, li.LinePosition) : -1;
    }

    // ---- attributes -------------------------------------------------------------------------

    private TextEdit? ForAttribute(XAttribute a, string text, LineIndex lines)
    {
        var p = OffsetOf(a, lines);
        if (p < 0) return null;
        var eq = text.IndexOf('=', p);
        if (eq < 0) return null;
        var q = eq + 1;
        while (q < text.Length && char.IsWhiteSpace(text[q])) q++;
        if (q >= text.Length || (text[q] != '"' && text[q] != '\'')) return null;
        var quote = text[q];
        var start = q + 1;
        var end = text.IndexOf(quote, start);
        if (end < 0) return null;
        var raw = text.Substring(start, end - start);
        var replacement = Compose(raw, s => EscapeAttribute(s, quote));
        return new TextEdit(start, end - start, raw, replacement);
    }

    // ---- text nodes --------------------------------------------------------------------------

    private TextEdit? ForText(XText t, string text, LineIndex lines)
    {
        var p = OffsetOf(t, lines);
        if (p >= 0)
        {
            var end = text.IndexOf('<', p);
            if (end < 0) end = text.Length;
            var raw = text.Substring(p, end - p);
            return new TextEdit(p, end - p, raw, Compose(raw, EscapeText));
        }

        // Text materialised lazily by LINQ to XML has no line info: fall back to the parent's content when it is the only node.
        if (t.Parent is { } parent && parent.Nodes().Count() == 1 && InnerSpan(parent, text, lines) is { } span && !span.SelfClosing)
        {
            var raw = text.Substring(span.Start, span.Length);
            if (raw.Contains("<![CDATA[", StringComparison.Ordinal)) return null;
            return new TextEdit(span.Start, span.Length, raw, Compose(raw, EscapeText));
        }
        return null;
    }

    private TextEdit? ForDelimited(XNode n, string text, LineIndex lines, string terminator, bool raw)
    {
        var p = OffsetOf(n, lines);
        if (p < 0) return null;
        var end = text.IndexOf(terminator, p, StringComparison.Ordinal);
        if (end < 0) return null;
        var original = text.Substring(p, end - p);
        return new TextEdit(p, end - p, original, Compose(original, raw ? s => s : EscapeText));
    }

    // ---- elements ----------------------------------------------------------------------------

    private TextEdit? ForElement(XElement e, string text, LineIndex lines)
    {
        if (InnerSpan(e, text, lines) is not { } span) return null;
        if (span.SelfClosing)
        {
            var tag = text.Substring(span.Start, span.Length);       // <name ... />
            var replacementInner = Compose(string.Empty, null);
            if (replacementInner.Length == 0) return null;          // nothing to put inside
            var open = tag[..^2].TrimEnd() + ">";
            var name = tag[1..].Split(new[] { ' ', '\t', '\r', '\n', '/', '>' }, 2)[0];
            var content = AsElementContent(replacementInner);
            return new TextEdit(span.Start, span.Length, tag, open + content + "</" + name + ">");
        }

        var raw = text.Substring(span.Start, span.Length);
        return new TextEdit(span.Start, span.Length, raw, AsElementContent(Compose(raw, null)));
    }

    /// <summary>Inner content span of an element, or the whole tag when it is self-closing.</summary>
    internal static (int Start, int Length, bool SelfClosing)? InnerSpan(XElement e, string text, LineIndex lines)
    {
        var p = OffsetOf(e, lines);
        if (p <= 0 || text[p - 1] != '<') return null;
        var tagStart = p - 1;
        var gt = ScanTagEnd(text, p);
        if (gt < 0) return null;
        if (text[gt - 1] == '/')
            return (tagStart, gt + 1 - tagStart, true);

        var innerStart = gt + 1;
        var depth = 0;
        var i = innerStart;
        while (i < text.Length)
        {
            var lt = text.IndexOf('<', i);
            if (lt < 0) return null;
            if (Starts(text, lt, "<!--")) { i = Skip(text, lt, "-->"); continue; }
            if (Starts(text, lt, "<![CDATA[")) { i = Skip(text, lt, "]]>"); continue; }
            if (Starts(text, lt, "<?")) { i = Skip(text, lt, "?>"); continue; }
            if (Starts(text, lt, "<!")) { i = Skip(text, lt, ">"); continue; }
            if (Starts(text, lt, "</"))
            {
                if (depth == 0) return (innerStart, lt - innerStart, false);
                depth--;
                i = Skip(text, lt, ">");
                continue;
            }
            var end = ScanTagEnd(text, lt + 1);
            if (end < 0) return null;
            if (text[end - 1] != '/') depth++;
            i = end + 1;
        }
        return null;
    }

    private static bool Starts(string text, int at, string token) => string.CompareOrdinal(text, at, token, 0, token.Length) == 0;

    private static int Skip(string text, int from, string terminator)
    {
        var idx = text.IndexOf(terminator, from + 1, StringComparison.Ordinal);
        return idx < 0 ? text.Length : idx + terminator.Length;
    }

    /// <summary>Index of the '>' closing a start tag, honouring quoted attribute values.</summary>
    private static int ScanTagEnd(string text, int from)
    {
        char quote = '\0';
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'') quote = c;
            else if (c == '>') return i;
        }
        return -1;
    }

    // ---- replacement composition -------------------------------------------------------------

    /// <summary>Builds the replacement, escaping the literal parts and substituting {value} with the raw original.</summary>
    private string Compose(string rawOriginal, Func<string, string>? escape)
    {
        var parts = _replacement.Split(ValueToken);
        var sb = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0) sb.Append(rawOriginal);
            sb.Append(escape is null ? parts[i] : escape(parts[i]));
        }
        return sb.ToString();
    }

    /// <summary>Element content: kept verbatim when it is well-formed XML content, otherwise escaped as text.</summary>
    private static string AsElementContent(string value)
    {
        if (value.IndexOfAny(new[] { '<', '&', '>' }) < 0) return value;
        try
        {
            using var sr = new StringReader("<r>" + value + "</r>");
            using var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            while (xr.Read()) { }
            return value;
        }
        catch (XmlException)
        {
            return EscapeText(value);
        }
    }

    private static string EscapeText(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;");

    private static string EscapeAttribute(string s, char quote)
    {
        s = s.Replace("&", "&amp;").Replace("<", "&lt;");
        return quote == '"' ? s.Replace("\"", "&quot;") : s.Replace("'", "&apos;");
    }
}
