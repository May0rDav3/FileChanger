using System.Windows;
using System.Windows.Input;
using Dv3.FileChanger.App.Services;
using Dv3.FileChanger.Core.Archives;
using Dv3.FileChanger.Core.Storage;
using Microsoft.Win32;

namespace Dv3.FileChanger.App.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        SevenZipBox.Text = settings.SevenZipPath ?? string.Empty;
        RarBox.Text = settings.RarPath ?? string.Empty;
        ConfirmBox.IsChecked = settings.ConfirmReplaceAll;
        WelcomeBox.IsChecked = settings.ShowWelcome;
        PreviewBox.IsChecked = settings.ShowReplacementPreview;
        MaxSizeBox.Text = settings.MaxFileSizeMb.ToString();
        DataFolderRun.Text = AppPaths.DataFolder;
        SevenZipBox.TextChanged += (_, _) => UpdateStatus();
        RarBox.TextChanged += (_, _) => UpdateStatus();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var sz = ArchiveHandlers.FindSevenZip(Empty(SevenZipBox.Text));
        SevenZipStatus.Text = sz is null ? "✕  Not found – .7z / .tar archives can be searched but not changed." : $"✓  Using {sz}";
        SevenZipStatus.Foreground = (System.Windows.Media.Brush)FindResource(sz is null ? "Warn" : "Ok");
        var rar = ArchiveHandlers.FindRar(Empty(RarBox.Text));
        RarStatus.Text = rar is null ? "✕  Not found – .rar archives can be searched but not changed." : $"✓  Using {rar}";
        RarStatus.Foreground = (System.Windows.Media.Brush)FindResource(rar is null ? "Warn" : "Ok");
    }

    private static string? Empty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Trim('"');

    private void OnBrowse7z(object sender, RoutedEventArgs e) => Browse(SevenZipBox, "7z.exe|7z.exe;7za.exe|Programs|*.exe");
    private void OnBrowseRar(object sender, RoutedEventArgs e) => Browse(RarBox, "Rar.exe|Rar.exe|Programs|*.exe");

    private static void Browse(System.Windows.Controls.TextBox box, string filter)
    {
        var dlg = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        if (dlg.ShowDialog() == true) box.Text = dlg.FileName;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MaxSizeBox.Text.Trim(), out var mb) || mb <= 0)
        {
            Dialogs.Warning("Check the size limit", "The file size limit must be a whole number of megabytes greater than 0.");
            return;
        }
        _settings.SevenZipPath = Empty(SevenZipBox.Text);
        _settings.RarPath = Empty(RarBox.Text);
        _settings.ConfirmReplaceAll = ConfirmBox.IsChecked == true;
        _settings.ShowWelcome = WelcomeBox.IsChecked == true;
        _settings.ShowReplacementPreview = PreviewBox.IsChecked == true;
        _settings.MaxFileSizeMb = mb;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
