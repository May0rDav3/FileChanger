using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Dv3.FileChanger.Core.Storage;

namespace Dv3.FileChanger.App.Views;

public partial class ManageListsWindow : Window
{
    private readonly ListLibrary _library;

    public ManageListsWindow(ListLibrary library)
    {
        InitializeComponent();
        _library = library;
        Refresh();
    }

    public LibraryEntry? OpenRequested { get; private set; }

    private void Refresh()
    {
        List.ItemsSource = null;
        List.ItemsSource = _library.Entries.ToList();
        Empty.Visibility = _library.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_library.Entries.Count > 0) List.SelectedIndex = 0;
    }

    private LibraryEntry? Selected => List.SelectedItem as LibraryEntry;

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (Selected is null) return;
        OpenRequested = Selected;
        DialogResult = true;
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Selected is null) return;
        _library.Remove(Selected.Path);
        Refresh();
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if (Selected is null || !File.Exists(Selected.Path)) return;
        Process.Start("explorer.exe", $"/select,\"{Selected.Path}\"");
    }

    private void OnClose(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
