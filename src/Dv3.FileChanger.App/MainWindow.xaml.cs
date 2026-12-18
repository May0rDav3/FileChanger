using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Dv3.FileChanger.App.Controls;
using Dv3.FileChanger.App.ViewModels;
using Dv3.FileChanger.Core.Models;
using Dv3.FileChanger.Core.Storage;
using ICSharpCode.AvalonEdit.Highlighting;

namespace Dv3.FileChanger.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly HitRenderer _hits = new();
    private ItemRef? _shownItem;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        RestoreWindowBounds();
        ConfigureEditor();

        _vm.PreviewRequested += OnPreviewRequested;
        _vm.FocusPairRequested += p => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => FocusPair(p));
        _vm.FocusPairsRequested += () => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => FocusPair(_vm.SelectedPair ?? _vm.Pairs.FirstOrDefault()));
        _vm.PropertyChanged += OnVmPropertyChanged;

        StateChanged += (_, _) => UpdateMaximizeState();
        Closing += OnClosing;
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        Drop += OnDrop;
        Loaded += (_, _) =>
        {
            UpdateMaximizeState();
            HandleCommandLine();
            if (Environment.GetEnvironmentVariable("DV3_SNAPSHOT") is { Length: > 0 } snap) _ = SnapshotAsync(snap);
            if (Environment.GetEnvironmentVariable("DV3_SELFTEST") is { Length: > 0 } dir) _ = SelfTestDialogsAsync(dir);
        };
    }

    // ===================================================================================== editor
    private void ConfigureEditor()
    {
        Editor.TextArea.TextView.BackgroundRenderers.Add(_hits);
        Editor.TextArea.SelectionBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x1E, 0x8F, 0xFF));
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.SelectionCornerRadius = 3;
        Editor.TextArea.Caret.CaretBrush = (Brush)FindResource("AccentHi");
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.ShowTabs = false;
        Editor.Options.HighlightCurrentLine = false;
        Editor.TextArea.TextView.LinkTextForegroundBrush = (Brush)FindResource("AccentHi");
    }

    private void OnPreviewRequested(PreviewRequest? req)
    {
        if (req is null)
        {
            _shownItem = null;
            Editor.Document = new ICSharpCode.AvalonEdit.Document.TextDocument();
            _hits.Set(Array.Empty<Hit>(), null);
            PreviewEmpty.Visibility = Visibility.Visible;
            Editor.TextArea.TextView.InvalidateLayer(ICSharpCode.AvalonEdit.Rendering.KnownLayer.Selection);
            return;
        }

        PreviewEmpty.Visibility = Visibility.Collapsed;
        if (_shownItem != req.Item || Editor.Document.TextLength != req.Document.Text.Length || !ReferenceEquals(Editor.Tag, req.Document))
        {
            Editor.Tag = req.Document;
            Editor.Document = new ICSharpCode.AvalonEdit.Document.TextDocument(req.Document.Text);
            Editor.SyntaxHighlighting = req.Document.IsBinary || req.Document.Text.Length > 8_000_000 ? null : DarkHighlighting.For(req.Item.FileName);
            _shownItem = req.Item;
        }

        _hits.Set(req.Hits, req.Current);
        Editor.TextArea.TextView.InvalidateLayer(ICSharpCode.AvalonEdit.Rendering.KnownLayer.Selection);

        if (req.Current is { } cur && cur.Start <= Editor.Document.TextLength)
        {
            var len = Math.Min(cur.Length, Editor.Document.TextLength - cur.Start);
            Editor.Select(cur.Start, len);
            var loc = Editor.Document.GetLocation(cur.Start);
            Editor.ScrollTo(loc.Line, loc.Column);
            Editor.TextArea.Caret.Offset = cur.Start;
        }
        else
        {
            Editor.Select(0, 0);
            Editor.ScrollToHome();
        }
    }

    // ===================================================================================== results tree
    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CurrentHit) && _vm.CurrentHit is { } hit)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => BringIntoView(hit));
        if (e.PropertyName == nameof(MainViewModel.ShowWelcome) && !_vm.ShowWelcome)
            Body.Effect = null;
    }

    private void BringIntoView(ResultHitViewModel hit)
    {
        var fileIndex = _vm.Results.IndexOf(hit.Parent);
        if (fileIndex < 0) return;
        if (Container(ResultsTree, hit.Parent, fileIndex) is not { } fileItem) return;
        fileItem.IsExpanded = true;
        fileItem.UpdateLayout();
        var hitItem = Container(fileItem, hit, hit.Parent.Children.IndexOf(hit));
        hitItem?.BringIntoView();
    }

    private static TreeViewItem? Container(ItemsControl parent, object item, int index)
    {
        if (parent.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem c) return c;
        if (index < 0) return null;
        parent.ApplyTemplate();
        var panel = FindChild<VirtualizingStackPanel>(parent);
        if (panel is null) return null;
        panel.BringIndexIntoViewPublic(index);
        parent.UpdateLayout();
        return parent.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem;
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var d = queue.Dequeue();
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var child = VisualTreeHelper.GetChild(d, i);
                if (child is T t) return t;
                queue.Enqueue(child);
            }
        }
        return null;
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsTree.SelectedItem is ResultHitViewModel) Editor.TextArea.Focus();
    }

    // ===================================================================================== pairs
    private void OnPairFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PairViewModel p }) _vm.SelectedPair = p;
    }

    private void FocusPair(PairViewModel? pair)
    {
        if (pair is null) return;
        PairsList.UpdateLayout();
        if (PairsList.ItemContainerGenerator.ContainerFromItem(pair) is not FrameworkElement container) return;
        container.BringIntoView();
        var box = FindChild<TextBox>(container);
        box?.Focus();
        box?.SelectAll();
    }

    // ===================================================================================== menus
    private void OnFindReplaceMenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, FindReplaceMenu)) return;
        BuildListMenu(FindReplaceMenu.Items);
    }

    private void OnSavedListsButton(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SavedListsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        BuildListMenu(menu.Items);
        menu.IsOpen = true;
    }

    private void BuildListMenu(ItemCollection items)
    {
        items.Clear();
        if (_vm.SavedLists.Count == 0)
            items.Add(new MenuItem { Header = "No saved lists yet", IsEnabled = false });
        foreach (var entry in _vm.SavedLists.Take(30))
        {
            items.Add(new MenuItem
            {
                Header = entry.Name,
                InputGestureText = $"{entry.Mode} · {entry.PairCount}",
                ToolTip = entry.Path,
                Command = _vm.OpenSavedListCommand,
                CommandParameter = entry,
                IsChecked = string.Equals(entry.Path, _vm.ListPath, StringComparison.OrdinalIgnoreCase),
            });
        }
        items.Add(new Separator());
        items.Add(new MenuItem { Header = "Load List from File…", Command = _vm.LoadListCommand, InputGestureText = "Ctrl+L" });
        items.Add(new MenuItem { Header = "Manage Saved Lists…", Command = _vm.ManageListsCommand });
    }

    private void OnBrowseFile(object sender, RoutedEventArgs e) { _vm.Kind = TargetKind.File; _vm.BrowseTargetCommand.Execute(null); }
    private void OnBrowseFolder(object sender, RoutedEventArgs e) { _vm.Kind = TargetKind.Folder; _vm.BrowseTargetCommand.Execute(null); }
    private void OnBrowseArchive(object sender, RoutedEventArgs e) { _vm.Kind = TargetKind.Archive; _vm.BrowseTargetCommand.Execute(null); }
    private void OnShowWelcome(object sender, RoutedEventArgs e) => _vm.ShowWelcome = true;

    private void OnDocs(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://github.com/May0rDav3/FileChanger#readme") { UseShellExecute = true });

    // ===================================================================================== drag & drop
    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            e.Effects = DragDropEffects.Copy;
            var f = files[0];
            DropText.Text = f.EndsWith(RuleList.FileExtension, StringComparison.OrdinalIgnoreCase) ? "Drop to load this Find & Replace list"
                : Directory.Exists(f) ? "Drop to search this folder"
                : Core.Archives.ArchiveHandlers.IsArchive(f) ? "Drop to search inside this archive"
                : "Drop to use this file";
            DropOverlay.Visibility = Visibility.Visible;
        }
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        var f = files[0];
        if (f.EndsWith(RuleList.FileExtension, StringComparison.OrdinalIgnoreCase)) _vm.TryLoadList(f, quiet: false);
        else _vm.SetTarget(f);
        _vm.ShowWelcome = false;
    }

    /// <summary>Dv3FileChanger.exe [target] [--list file.dv3fr] — pre-fills the window.</summary>
    private void HandleCommandLine()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if ((a is "--list" or "-l") && i + 1 < args.Count) { _vm.TryLoadList(args[++i], quiet: false); _vm.ShowWelcome = false; }
            else if (a.EndsWith(RuleList.FileExtension, StringComparison.OrdinalIgnoreCase) && File.Exists(a)) { _vm.TryLoadList(a, quiet: false); _vm.ShowWelcome = false; }
            else if (File.Exists(a) || Directory.Exists(a)) { _vm.SetTarget(a); }
        }
    }

    /// <summary>Developer aid (env DV3_SNAPSHOT=path.png, DV3_SNAPSHOT_STATE=welcome|results): renders the window to a PNG and exits.</summary>
    private async Task SnapshotAsync(string path)
    {
        var state = Environment.GetEnvironmentVariable("DV3_SNAPSHOT_STATE") ?? "welcome";
        await Task.Delay(800);
        if (state != "welcome")
        {
            _vm.ShowWelcome = false;
            _vm.FindNextCommand.Execute(null);
            for (var i = 0; i < 100 && (_vm.IsBusy || _vm.CurrentHit is null); i++) await Task.Delay(100);
            if (state == "next") { _vm.FindNextCommand.Execute(null); await Task.Delay(300); _vm.FindNextCommand.Execute(null); }
            await Task.Delay(700);
        }
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(ActualWidth * dpi.DpiScaleX), (int)(ActualHeight * dpi.DpiScaleY),
            96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bmp.Render(this);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using (var fs = File.Create(path)) enc.Save(fs);
        _vm.IsDirty = false;
        Application.Current.Shutdown();
    }

    /// <summary>Developer aid (env DV3_SELFTEST=folder): opens every secondary window through its real command, saves a PNG of each
    /// to the folder, closes it, writes selftest.log with any exception and exits.</summary>
    private async Task SelfTestDialogsAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new System.Text.StringBuilder();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => File.AppendAllText(Path.Combine(dir, "selftest.log"), "UNHANDLED " + e.ExceptionObject + "\n");
        Application.Current.DispatcherUnhandledException += (_, e) => log.AppendLine("DISPATCHER " + e.Exception);
        await Task.Delay(800);
        _vm.ShowWelcome = false;
        var steps = new (string Name, System.Windows.Input.ICommand Command)[]
        {
            ("about", _vm.AboutCommand), ("cheatsheet", _vm.CheatSheetCommand), ("settings", _vm.OpenSettingsCommand), ("lists", _vm.ManageListsCommand),
        };
        foreach (var (name, command) in steps)
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var w = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x != this && x.IsVisible);
                if (w is null) { log.AppendLine($"{name}: NO WINDOW OPENED"); return; }
                try { RenderTo(w, Path.Combine(dir, name + ".png")); log.AppendLine($"{name}: ok ({w.GetType().Name} {w.ActualWidth:0}x{w.ActualHeight:0})"); }
                catch (Exception ex) { log.AppendLine($"{name}: render failed {ex}"); }
                w.Close();
            };
            timer.Start();
            try { command.Execute(null); }
            catch (Exception ex) { log.AppendLine($"{name}: EXCEPTION {ex}"); }
            await Task.Delay(1200);
        }
        // Replace All + Undo round trip on a scratch copy (DV3_SELFTEST_TARGET = a file to work on).
        if (Environment.GetEnvironmentVariable("DV3_SELFTEST_TARGET") is { Length: > 0 } target && File.Exists(target))
        {
            var before = File.ReadAllBytes(target);
            var closer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            var n = 0;
            closer.Tick += (_, _) =>
            {
                foreach (var w in Application.Current.Windows.OfType<Window>().Where(x => x != this && x.IsVisible).ToList())
                {
                    try { RenderTo(w, Path.Combine(dir, $"dialog{++n}.png")); } catch { }
                    var primary = FindPrimary(w);
                    if (primary is not null) primary.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    else w.Close();
                }
            };
            closer.Start();
            _vm.SetTarget(target);
            _vm.Pairs[0].Find = "old";
            _vm.Pairs[0].Replace = "NEW";
            _vm.ReplaceAllCommand.Execute(null);
            await Task.Delay(500);
            for (var i = 0; i < 100 && _vm.IsBusy; i++) await Task.Delay(100);
            await Task.Delay(1500);
            var changed = !File.ReadAllBytes(target).SequenceEqual(before);
            log.AppendLine($"replaceall: changed={changed} canUndo={_vm.CanUndo} undoText='{_vm.UndoText}'");
            RenderTo(this, Path.Combine(dir, "main-after-replace.png"));
            _vm.UndoCommand.Execute(null);
            await Task.Delay(500);
            for (var i = 0; i < 100 && _vm.IsBusy; i++) await Task.Delay(100);
            await Task.Delay(800);
            log.AppendLine($"undo: restored={File.ReadAllBytes(target).SequenceEqual(before)} canUndo={_vm.CanUndo} status='{_vm.Status}'");
            closer.Stop();
        }

        File.WriteAllText(Path.Combine(dir, "selftest.log"), log.ToString());
        _vm.IsDirty = false;
        Application.Current.Shutdown();
    }

    private static System.Windows.Controls.Button? FindPrimary(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is System.Windows.Controls.Button { IsDefault: true } b) return b;
            if (FindPrimary(c) is { } found) return found;
        }
        return null;
    }

    private static void RenderTo(Window w, string path)
    {
        w.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w.ActualWidth * dpi.DpiScaleX), (int)(w.ActualHeight * dpi.DpiScaleY),
            96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bmp.Render(w);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    // ===================================================================================== window
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void UpdateMaximizeState()
    {
        var max = WindowState == WindowState.Maximized;
        Root.Margin = max ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = max ? "\uE923" : "\uE922";
        MaxButton.ToolTip = max ? "Restore" : "Maximize";
    }

    private void RestoreWindowBounds()
    {
        var s = _vm.Settings;
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        if (!double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop) &&
            s.WindowLeft >= SystemParameters.VirtualScreenLeft - 50 && s.WindowTop >= SystemParameters.VirtualScreenTop - 50 &&
            s.WindowLeft < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            s.WindowTop < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.WindowLeft;
            Top = s.WindowTop;
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_vm.IsBusy && !Services.Dialogs.Confirm("A job is still running", "Cancel it and close Dv3 FileChanger?", "Close"))
        {
            e.Cancel = true;
            return;
        }
        if (!_vm.ConfirmDiscard())
        {
            e.Cancel = true;
            return;
        }
        _vm.CancelCommand.Execute(null);
        _vm.UndoJournal.Dispose();          // removes the undo snapshots from %TEMP%
        var s = _vm.Settings;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        var b = RestoreBoundsRect();
        s.WindowLeft = b.Left;
        s.WindowTop = b.Top;
        s.WindowWidth = b.Width;
        s.WindowHeight = b.Height;
        _vm.SaveState();
    }

    private Rect RestoreBoundsRect() => WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
}
