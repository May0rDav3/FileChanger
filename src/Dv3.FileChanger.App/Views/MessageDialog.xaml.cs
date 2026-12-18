using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Dv3.FileChanger.App.Views;

public enum DialogKind { Info, Success, Warning, Error, Question }

public partial class MessageDialog : Window
{
    public string? Result { get; private set; }
    public bool IsChecked => Check.IsChecked == true;
    public string InputText => InputBox.Text;

    public MessageDialog(string title, string message, DialogKind kind, IReadOnlyList<(string Text, string Id, bool Primary)> buttons,
        string? detail = null, string? checkText = null, string? input = null)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        if (!string.IsNullOrEmpty(detail))
        {
            DetailText.Text = detail;
            DetailHost.Visibility = Visibility.Visible;
        }
        if (checkText is not null)
        {
            Check.Content = checkText;
            Check.Visibility = Visibility.Visible;
        }
        if (input is not null)
        {
            InputBox.Text = input;
            InputBox.Visibility = Visibility.Visible;
            Loaded += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
        }

        var (glyph, color) = kind switch
        {
            DialogKind.Success => ("\uE73E", (Brush)FindResource("Ok")),
            DialogKind.Warning => ("\uE7BA", (Brush)FindResource("Warn")),
            DialogKind.Error => ("\uEA39", (Brush)FindResource("Err")),
            DialogKind.Question => ("\uE9CE", (Brush)FindResource("AccentHi")),
            _ => ("\uE946", (Brush)FindResource("AccentHi")),
        };
        IconGlyph.Text = glyph;
        IconGlyph.Foreground = color;
        IconPlate.Background = new SolidColorBrush(((SolidColorBrush)color).Color) { Opacity = 0.14 };

        foreach (var (text, id, primary) in buttons)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = 96,
                Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)FindResource(primary ? "PrimaryButton" : typeof(Button)),
                IsDefault = primary,
                IsCancel = id == "cancel" || (id == "no" && !buttons.Any(x => x.Id == "cancel")),
            };
            b.Click += (_, _) => { Result = id; DialogResult = id is not ("cancel" or "no"); };
            Buttons.Children.Add(b);
        }
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Result = "cancel"; DialogResult = false; }
        };
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
