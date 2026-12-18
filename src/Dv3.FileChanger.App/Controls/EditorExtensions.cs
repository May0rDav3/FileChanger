using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using Dv3.FileChanger.Core.Models;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;

namespace Dv3.FileChanger.App.Controls;

/// <summary>Draws every match of the current file in the preview, the current one with a glow.</summary>
public sealed class HitRenderer : IBackgroundRenderer
{
    private List<Hit> _hits = new();
    private Hit? _current;

    private static readonly Brush Fill = Frozen(new SolidColorBrush(Color.FromArgb(0x38, 0x1E, 0x8F, 0xFF)));
    private static readonly Pen Outline = FrozenPen(Color.FromArgb(0x70, 0x1E, 0x8F, 0xFF), 1);
    private static readonly Brush CurrentFill = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0x1E, 0x8F, 0xFF)));
    private static readonly Pen CurrentOutline = FrozenPen(Color.FromRgb(0x5C, 0xB6, 0xFF), 1.5);

    public KnownLayer Layer => KnownLayer.Selection;

    public void Set(IEnumerable<Hit> hits, Hit? current)
    {
        _hits = hits.OrderBy(h => h.Start).ToList();
        _current = current;
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_hits.Count == 0 || textView.Document is null || !textView.VisualLinesValid) return;
        var lines = textView.VisualLines;
        if (lines.Count == 0) return;
        var from = lines[0].FirstDocumentLine.Offset;
        var to = lines[^1].LastDocumentLine.EndOffset;
        var docLength = textView.Document.TextLength;

        // first hit that could be visible
        int lo = 0, hi = _hits.Count - 1, first = _hits.Count;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (_hits[mid].Start + Math.Max(1, _hits[mid].Length) >= from) { first = mid; hi = mid - 1; }
            else lo = mid + 1;
        }

        for (var i = first; i < _hits.Count && _hits[i].Start <= to; i++)
        {
            var h = _hits[i];
            if (h.Start > docLength) break;
            var isCurrent = _current is not null && h.Start == _current.Start && h.PairIndex == _current.PairIndex;
            var segment = new TextSegment { StartOffset = h.Start, Length = Math.Max(0, Math.Min(Math.Max(h.Length, 1), docLength - h.Start)) };
            foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
            {
                var rect = new Rect(r.X - 1, r.Y, Math.Max(r.Width + 2, 3), r.Height);
                drawingContext.DrawRoundedRectangle(isCurrent ? CurrentFill : Fill, isCurrent ? CurrentOutline : Outline, rect, 3, 3);
            }
        }
    }

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }
    private static Pen FrozenPen(Color c, double w) { var p = new Pen(new SolidColorBrush(c), w); p.Freeze(); return p; }
}

/// <summary>AvalonEdit's built-in syntax definitions, re-coloured for a dark background.</summary>
public static class DarkHighlighting
{
    private static readonly Dictionary<string, IHighlightingDefinition?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static List<XshdSyntaxDefinition>? _definitions;

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        [".config"] = ".xml", [".csproj"] = ".xml", [".vbproj"] = ".xml", [".props"] = ".xml", [".targets"] = ".xml", [".resx"] = ".xml",
        [".xaml"] = ".xml", [".nuspec"] = ".xml", [".manifest"] = ".xml", [".svg"] = ".xml", [".xsd"] = ".xml", [".xsl"] = ".xml",
        [".xslt"] = ".xml", [".wsdl"] = ".xml", [".dtsx"] = ".xml", [".plist"] = ".xml", [".rdl"] = ".xml", [".htm"] = ".html",
        [".json"] = ".js", [".jsonc"] = ".js",
    };

    public static IHighlightingDefinition? For(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext)) return null;
        if (Aliases.TryGetValue(ext, out var alias)) ext = alias;
        lock (Cache)
        {
            if (Cache.TryGetValue(ext, out var cached)) return cached;
            IHighlightingDefinition? def = null;
            try
            {
                var xshd = Definitions().FirstOrDefault(d => d.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase));
                if (xshd is not null)
                {
                    foreach (var color in xshd.Elements.OfType<XshdColor>()) Recolor(color);
                    def = HighlightingLoader.Load(xshd, HighlightingManager.Instance);
                }
            }
            catch (Exception ex) when (ex is XmlException or IOException or HighlightingDefinitionInvalidException) { def = null; }
            Cache[ext] = def;
            return def;
        }
    }

    private static List<XshdSyntaxDefinition> Definitions()
    {
        if (_definitions is not null) return _definitions;
        var list = new List<XshdSyntaxDefinition>();
        var asm = typeof(HighlightingManager).Assembly;
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.EndsWith(".xshd", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var s = asm.GetManifestResourceStream(name);
                if (s is null) continue;
                using var reader = XmlReader.Create(s);
                list.Add(HighlightingLoader.LoadXshd(reader));
            }
            catch (Exception ex) when (ex is XmlException or HighlightingDefinitionInvalidException) { }
        }
        return _definitions = list;
    }

    private static void Recolor(XshdColor color)
    {
        if (color.Foreground?.GetColor(null) is not { } c) return;
        color.Foreground = new SimpleHighlightingBrush(Brighten(c));
        color.Background = null;
        color.FontWeight = null;
    }

    /// <summary>Keeps the hue, raises the lightness so the colour reads well on near-black.</summary>
    private static Color Brighten(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = 0, s, l = (max + min) / 2;
        var d = max - min;
        if (d < 1e-6) { h = 0; s = 0; }
        else
        {
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6;
        }
        l = Math.Max(l, 0.70);
        s = Math.Min(1, s * 0.85 + 0.1);
        return FromHsl(h, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        if (s == 0) { var v = (byte)(l * 255); return Color.FromRgb(v, v, v); }
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        double Hue(double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        return Color.FromRgb((byte)(Hue(h + 1.0 / 3) * 255), (byte)(Hue(h) * 255), (byte)(Hue(h - 1.0 / 3) * 255));
    }
}
