using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Dv3.FileChanger.Core.Text;

namespace Dv3.FileChanger.App.Controls;

/// <summary>A one-line text block that highlights a range (the match) and optionally shows the replacement inline.</summary>
public sealed class HighlightTextBlock : TextBlock
{
    public static readonly DependencyProperty SourceTextProperty = Register(nameof(SourceText), typeof(string), string.Empty);
    public static readonly DependencyProperty HighlightStartProperty = Register(nameof(HighlightStart), typeof(int), 0);
    public static readonly DependencyProperty HighlightLengthProperty = Register(nameof(HighlightLength), typeof(int), 0);
    public static readonly DependencyProperty ReplacementProperty = Register(nameof(Replacement), typeof(string), null);
    public static readonly DependencyProperty ShowReplacementProperty = Register(nameof(ShowReplacement), typeof(bool), true);

    private static DependencyProperty Register(string name, Type type, object? def) =>
        DependencyProperty.Register(name, type, typeof(HighlightTextBlock), new PropertyMetadata(def, (d, _) => ((HighlightTextBlock)d).Rebuild()));

    public string SourceText { get => (string)GetValue(SourceTextProperty); set => SetValue(SourceTextProperty, value); }
    public int HighlightStart { get => (int)GetValue(HighlightStartProperty); set => SetValue(HighlightStartProperty, value); }
    public int HighlightLength { get => (int)GetValue(HighlightLengthProperty); set => SetValue(HighlightLengthProperty, value); }
    public string? Replacement { get => (string?)GetValue(ReplacementProperty); set => SetValue(ReplacementProperty, value); }
    public bool ShowReplacement { get => (bool)GetValue(ShowReplacementProperty); set => SetValue(ShowReplacementProperty, value); }

    private static readonly Brush MatchBg = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x1E, 0x8F, 0xFF)));
    private static readonly Brush MatchFg = Freeze(new SolidColorBrush(Color.FromRgb(0xBF, 0xE2, 0xFF)));
    private static readonly Brush ReplBg = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0x3D, 0xDC, 0x97)));
    private static readonly Brush ReplFg = Freeze(new SolidColorBrush(Color.FromRgb(0x8D, 0xF0, 0xC4)));
    private static readonly Brush Dim = Freeze(new SolidColorBrush(Color.FromRgb(0x9A, 0xA4, 0xB6)));

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    private void Rebuild()
    {
        Inlines.Clear();
        var text = SourceText ?? string.Empty;
        var start = Math.Clamp(HighlightStart, 0, text.Length);
        var len = Math.Clamp(HighlightLength, 0, text.Length - start);
        var before = text[..start].TrimStart();
        var trimmed = text[..start].Length - before.Length;
        if (trimmed > 0 && before.Length == 0) before = string.Empty;

        if (before.Length > 90) before = "…" + before[^89..];
        Inlines.Add(new Run(Clean(before)) { Foreground = Dim });
        var match = text.Substring(start, len);
        if (match.Length == 0 && len == 0)
            Inlines.Add(new Run("⁞") { Foreground = MatchFg, Background = MatchBg });
        else
            Inlines.Add(new Run(EscapeSequences.Visualize(match, 160)) { Background = MatchBg, Foreground = MatchFg, FontWeight = FontWeights.SemiBold });

        if (ShowReplacement && Replacement is not null)
        {
            Inlines.Add(new Run("  →  ") { Foreground = Dim });
            Inlines.Add(new Run(Replacement.Length == 0 ? "∅" : EscapeSequences.Visualize(Replacement, 160)) { Background = ReplBg, Foreground = ReplFg });
            Inlines.Add(new Run("  "));
        }
        var after = text[(start + len)..];
        if (after.Length > 160) after = after[..160] + "…";
        Inlines.Add(new Run(Clean(after)) { Foreground = Dim });
    }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\0', '·');
}
