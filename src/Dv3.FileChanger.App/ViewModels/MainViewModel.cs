using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Dv3.FileChanger.App.Infrastructure;
using Dv3.FileChanger.App.Services;
using Dv3.FileChanger.App.Views;
using Dv3.FileChanger.Core.Archives;
using Dv3.FileChanger.Core.Engine;
using Dv3.FileChanger.Core.Matching;
using Dv3.FileChanger.Core.Models;
using Dv3.FileChanger.Core.Storage;
using Dv3.FileChanger.Core.Text;
using Microsoft.Win32;

namespace Dv3.FileChanger.App.ViewModels;

/// <summary>Everything the preview pane needs to show a document.</summary>
public sealed record PreviewRequest(ItemRef Item, TextDocument Document, IReadOnlyList<Hit> Hits, Hit? Current);

public sealed class MainViewModel : ObservableObject
{
    private readonly ListLibrary _library = new();
    private ChangeSession? _session;
    private string? _sessionKey;
    private string? _resultsKey;
    private CancellationTokenSource? _cts;
    private bool _loadingList;
    private ItemRef? _previewItem;
    private TextDocument? _previewDoc;
    private int _previewVersion;

    public MainViewModel()
    {
        Settings = AppSettings.Load();
        ApplySettings();

        Pairs.CollectionChanged += (_, _) => { Renumber(); MarkDirty(); };
        ResultHitViewModel.AnySelected += OnHitSelected;

        // ---- commands -------------------------------------------------------------------------
        BrowseTargetCommand = new RelayCommand(BrowseTarget);
        BrowseOutputCommand = new RelayCommand(BrowseOutput);
        SetKindCommand = new RelayCommand(p => Kind = Enum.Parse<TargetKind>((string)p!));
        OpenRecentTargetCommand = new RelayCommand(p => SetTarget((string)p!));

        NewListCommand = new RelayCommand(NewList);
        LoadListCommand = new RelayCommand(() => LoadListFromFile());
        SaveListCommand = new RelayCommand(() => SaveList(false));
        SaveListAsCommand = new RelayCommand(() => SaveList(true));
        RenameListCommand = new RelayCommand(RenameList);
        OpenSavedListCommand = new RelayCommand(p => OpenSaved((LibraryEntry)p!));
        ManageListsCommand = new RelayCommand(ManageLists);

        AddPairCommand = new RelayCommand(() => AddPair());
        RemovePairCommand = new RelayCommand(p => RemovePair(p as PairViewModel ?? SelectedPair), p => (p as PairViewModel ?? SelectedPair) is not null);
        DuplicatePairCommand = new RelayCommand(p => DuplicatePair(p as PairViewModel ?? SelectedPair), p => (p as PairViewModel ?? SelectedPair) is not null);
        MoveUpCommand = new RelayCommand(p => Move(p as PairViewModel ?? SelectedPair, -1));
        MoveDownCommand = new RelayCommand(p => Move(p as PairViewModel ?? SelectedPair, +1));
        ClearPairsCommand = new RelayCommand(ClearPairs, () => Pairs.Count > 0);

        FindAllCommand = new AsyncCommand(() => FindAllAsync(), () => !IsBusy);
        FindNextCommand = new AsyncCommand(() => FindNextAsync(+1), () => !IsBusy);
        FindPreviousCommand = new AsyncCommand(() => FindNextAsync(-1), () => !IsBusy);
        ReplaceCommand = new AsyncCommand(ReplaceCurrentAsync, () => !IsBusy);
        ReplaceAllCommand = new AsyncCommand(ReplaceAllAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        UndoCommand = new AsyncCommand(UndoAsync, () => !IsBusy && UndoJournal.CanUndo);
        UndoJournal.Changed += () => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(UndoText));
            CommandManager.InvalidateRequerySuggested();
        });

        CopyCommandLineCommand = new RelayCommand(CopyCommandLine);
        OpenSettingsCommand = new RelayCommand(OpenSettings);
        AboutCommand = new RelayCommand(() => new AboutWindow { Owner = Application.Current.MainWindow }.ShowDialog());
        CheatSheetCommand = new RelayCommand(ShowCheatSheet);
        ClearResultsCommand = new RelayCommand(ClearResults);
        ClearLogCommand = new RelayCommand(() => { Log.Clear(); OnPropertyChanged(nameof(LogBadge)); });
        RevealCommand = new RelayCommand(p => Reveal(p));
        DismissWelcomeCommand = new RelayCommand(() => ShowWelcome = false);
        WelcomeNewCommand = new RelayCommand(() => { NewList(); ShowWelcome = false; FocusPairsRequested?.Invoke(); });
        WelcomeLoadCommand = new RelayCommand(() => { if (LoadListFromFile()) ShowWelcome = false; });
        WelcomeOpenCommand = new RelayCommand(p => { if (OpenSaved((LibraryEntry)p!)) ShowWelcome = false; });
        ExitCommand = new RelayCommand(() => Application.Current.MainWindow?.Close());

        // ---- initial list ----------------------------------------------------------------------
        RefreshLibrary();
        if (Settings.LastListPath is { } last && File.Exists(last) && TryLoadList(last, quiet: true)) { }
        else NewList();
        ShowWelcome = Settings.ShowWelcome;
        IsDirty = false;
        AddLog(new LogEntry(DateTime.Now, LogLevel.Info, $"Ready. 7-Zip: {(ArchiveHandlers.FindSevenZip(Settings.SevenZipPath) is null ? "not found" : "available")}, WinRAR: {(ArchiveHandlers.FindRar(Settings.RarPath) is null ? "not found" : "available")}."));
    }

    public AppSettings Settings { get; }
    public string AppVersion { get; } = "v" + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(2) ?? "2.0");

    // =========================================================================================
    // Target
    // =========================================================================================
    private string _targetPath = string.Empty;
    private TargetKind _kind = TargetKind.File;
    private string _include = "*.*";
    private string _exclude = string.Empty;
    private bool _recurse = true;
    private bool _useOutput;
    private string _outputPath = string.Empty;
    private bool _copyUnchanged;
    private BackupMode _backup = BackupMode.Changed;
    private bool _preserveTimestamps = true;
    private bool _includeBinary;
    private bool _includeHidden;
    private string _encoding = AutoEncoding;
    public const string AutoEncoding = "Auto-detect";

    public string TargetPath { get => _targetPath; set { if (Set(ref _targetPath, value ?? string.Empty)) { OnPropertyChanged(nameof(TargetSummary)); OnPropertyChanged(nameof(HasTarget)); OnPropertyChanged(nameof(BackupHint)); Invalidate(); } } }
    public bool HasTarget => !string.IsNullOrWhiteSpace(_targetPath);

    public TargetKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsFileKind)); OnPropertyChanged(nameof(IsFolderKind)); OnPropertyChanged(nameof(IsArchiveKind));
            OnPropertyChanged(nameof(ShowFilters)); OnPropertyChanged(nameof(TargetPlaceholder)); OnPropertyChanged(nameof(TargetSummary));
            OnPropertyChanged(nameof(BackupHint));
            Invalidate();
        }
    }
    public bool IsFileKind { get => _kind == TargetKind.File; set { if (value) Kind = TargetKind.File; } }
    public bool IsFolderKind { get => _kind == TargetKind.Folder; set { if (value) Kind = TargetKind.Folder; } }
    public bool IsArchiveKind { get => _kind == TargetKind.Archive; set { if (value) Kind = TargetKind.Archive; } }
    public bool ShowFilters => _kind != TargetKind.File;
    public string TargetPlaceholder => _kind switch
    {
        TargetKind.Folder => "Choose or drop a folder…",
        TargetKind.Archive => "Choose or drop a .zip / .7z / .rar archive…",
        _ => "Choose or drop any file…",
    };
    public string TargetSummary => string.IsNullOrWhiteSpace(_targetPath) ? "No target selected" : Path.GetFileName(_targetPath.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : _targetPath;

    public string Include { get => _include; set { if (Set(ref _include, value ?? string.Empty)) { Invalidate(); MarkDirty(); } } }
    public string Exclude { get => _exclude; set { if (Set(ref _exclude, value ?? string.Empty)) { Invalidate(); MarkDirty(); } } }
    public bool Recurse { get => _recurse; set { if (Set(ref _recurse, value)) { Invalidate(); MarkDirty(); } } }
    public bool UseOutput { get => _useOutput; set { if (Set(ref _useOutput, value)) { OnPropertyChanged(nameof(InPlace)); OnPropertyChanged(nameof(BackupHint)); Invalidate(); } } }
    public bool InPlace { get => !_useOutput; set => UseOutput = !value; }
    public string OutputPath { get => _outputPath; set { if (Set(ref _outputPath, value ?? string.Empty)) Invalidate(); } }
    public bool CopyUnchanged { get => _copyUnchanged; set { if (Set(ref _copyUnchanged, value)) Invalidate(); } }
    public BackupMode Backup { get => _backup; set { if (Set(ref _backup, value)) { OnPropertyChanged(nameof(BackupHint)); Invalidate(); } } }
    public BackupMode[] BackupModes { get; } = { BackupMode.Changed, BackupMode.Full, BackupMode.None };
    public bool PreserveTimestamps { get => _preserveTimestamps; set { if (Set(ref _preserveTimestamps, value)) Invalidate(); } }
    public bool IncludeBinary { get => _includeBinary; set { if (Set(ref _includeBinary, value)) Invalidate(); } }
    public bool IncludeHidden { get => _includeHidden; set { if (Set(ref _includeHidden, value)) Invalidate(); } }
    public string ForcedEncoding { get => _encoding; set { if (Set(ref _encoding, value ?? AutoEncoding)) Invalidate(); } }
    public string[] Encodings { get; } = { AutoEncoding, "utf-8", "utf-16", "utf-16be", "utf-32", "windows-1252", "iso-8859-1", "windows-1250", "windows-1251", "shift_jis", "gb2312", "us-ascii" };

    public string BackupHint
    {
        get
        {
            if (_useOutput) return "The target is left untouched. Changed files are written to the output location.";
            var name = string.IsNullOrWhiteSpace(_targetPath) ? "target" : Path.GetFileName(_targetPath.TrimEnd('\\', '/'));
            return _backup switch
            {
                BackupMode.None => "No backup will be made – changes are written straight into the original.",
                BackupMode.Full when _kind == TargetKind.Folder => $"A full copy is made as “{name}_backup” before the first change.",
                _ when _kind == TargetKind.Folder => $"Each changed file is copied into “{name}_backup” first.",
                _ => $"The original is copied to “{ChangeSession.BackupFileName(name)}” before it is changed.",
            };
        }
    }

    public ObservableCollection<string> RecentTargets { get; } = new();

    // =========================================================================================
    // Rules
    // =========================================================================================
    private string _listName = "Untitled list";
    private string? _listPath;
    private string? _listDescription;
    private bool _isDirty;
    private ReplaceMode _mode = ReplaceMode.Standard;
    private bool _matchCase = true, _wholeWord, _multiline = true, _dotAll;
    private PairViewModel? _selectedPair;

    public ObservableCollection<PairViewModel> Pairs { get; } = new();
    public ObservableCollection<LibraryEntry> SavedLists { get; } = new();
    public bool HasSavedLists => SavedLists.Count > 0;

    public string ListName { get => _listName; set { if (Set(ref _listName, value)) { OnPropertyChanged(nameof(WindowTitle)); MarkDirty(); } } }
    public string? ListPath { get => _listPath; private set { if (Set(ref _listPath, value)) OnPropertyChanged(nameof(ListPathLabel)); } }
    public string ListPathLabel => _listPath ?? "Not saved yet";
    public bool IsDirty { get => _isDirty; set { if (Set(ref _isDirty, value)) OnPropertyChanged(nameof(WindowTitle)); } }
    public string WindowTitle => $"Dv3 FileChanger by David McKenzie — {_listName}{(_isDirty ? " •" : "")}";

    public ReplaceMode Mode
    {
        get => _mode;
        set
        {
            if (!Set(ref _mode, value)) return;
            OnPropertyChanged(nameof(IsStandard)); OnPropertyChanged(nameof(IsExtended)); OnPropertyChanged(nameof(IsXPath)); OnPropertyChanged(nameof(IsRegex));
            OnPropertyChanged(nameof(ModeDescription)); OnPropertyChanged(nameof(FindPlaceholder)); OnPropertyChanged(nameof(ReplacePlaceholder));
            OnPropertyChanged(nameof(TextOptionsEnabled)); OnPropertyChanged(nameof(RegexOptionsVisible));
            ValidateAll(); Invalidate(); MarkDirty();
        }
    }
    public bool IsStandard { get => _mode == ReplaceMode.Standard; set { if (value) Mode = ReplaceMode.Standard; } }
    public bool IsExtended { get => _mode == ReplaceMode.Extended; set { if (value) Mode = ReplaceMode.Extended; } }
    public bool IsXPath { get => _mode == ReplaceMode.XPath; set { if (value) Mode = ReplaceMode.XPath; } }
    public bool IsRegex { get => _mode == ReplaceMode.Regex; set { if (value) Mode = ReplaceMode.Regex; } }
    public bool TextOptionsEnabled => _mode != ReplaceMode.XPath;
    public bool RegexOptionsVisible => _mode == ReplaceMode.Regex;

    public bool MatchCase { get => _matchCase; set { if (Set(ref _matchCase, value)) { Invalidate(); MarkDirty(); } } }
    public bool WholeWord { get => _wholeWord; set { if (Set(ref _wholeWord, value)) { Invalidate(); MarkDirty(); } } }
    public bool Multiline { get => _multiline; set { if (Set(ref _multiline, value)) { Invalidate(); MarkDirty(); } } }
    public bool DotAll { get => _dotAll; set { if (Set(ref _dotAll, value)) { Invalidate(); MarkDirty(); } } }

    public PairViewModel? SelectedPair
    {
        get => _selectedPair;
        set
        {
            if (_selectedPair is not null) _selectedPair.IsSelected = false;
            Set(ref _selectedPair, value);
            if (value is not null) value.IsSelected = true;
        }
    }

    public string ModeDescription => _mode switch
    {
        ReplaceMode.Standard => "Plain text. What you type is exactly what is found and written.",
        ReplaceMode.Extended => @"Text with escape sequences: \r \n \t \0 \\ \xHH \uHHHH \oNNN \dNNN \bNNNNNNNN — for line breaks, tabs and other invisible characters.",
        ReplaceMode.XPath => "XML aware. Find = XPath selecting attributes, elements or text(); Replace = new value ({value} = current value). Default namespace prefix: ns:",
        _ => @".NET regular expressions. Use $1, ${name} and $0 in the replacement; \n \r \t are understood too.",
    };
    public string FindPlaceholder => _mode switch
    {
        ReplaceMode.XPath => "//appSettings/add[@key='Server']/@value",
        ReplaceMode.Regex => @"(?<=Version=)\d+\.\d+",
        ReplaceMode.Extended => @"\r\n",
        _ => "Find this…",
    };
    public string ReplacePlaceholder => _mode switch
    {
        ReplaceMode.XPath => "new value",
        ReplaceMode.Regex => "2.0",
        ReplaceMode.Extended => @"\n",
        _ => "Replace with that…",
    };

    // =========================================================================================
    // Results, preview, log, status
    // =========================================================================================
    private bool _isBusy;
    private double _progress;
    private bool _indeterminate;
    private string _status = "Ready";
    private string _statusDetail = string.Empty;
    private LogLevel _statusLevel = LogLevel.Info;
    private bool _resultsStale;
    private ResultHitViewModel? _currentHit;
    private string _previewTitle = "Preview";
    private string _previewInfo = string.Empty;
    private int _totalHits;
    private bool _showWelcome;
    private int _selectedTab;

    public ObservableCollection<ResultFileViewModel> Results { get; } = new();
    public ObservableCollection<LogItemViewModel> Log { get; } = new();

    public bool IsBusy { get => _isBusy; set { if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public bool Indeterminate { get => _indeterminate; set => Set(ref _indeterminate, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string StatusDetail { get => _statusDetail; set => Set(ref _statusDetail, value); }
    public LogLevel StatusLevel { get => _statusLevel; set => Set(ref _statusLevel, value); }
    public bool ResultsStale { get => _resultsStale; set => Set(ref _resultsStale, value); }
    public int TotalHits { get => _totalHits; set { if (Set(ref _totalHits, value)) OnPropertyChanged(nameof(ResultsHeader)); } }
    public string ResultsHeader => Results.Count == 0 ? "Results" : $"Results  ·  {TotalHits:N0} in {Results.Count:N0} file{(Results.Count == 1 ? "" : "s")}";
    public string LogBadge => Log.Count(l => l.Level is LogLevel.Error or LogLevel.Warning) is var n and > 0 ? $"Activity  ·  {n}" : "Activity";
    public ResultHitViewModel? CurrentHit { get => _currentHit; private set { if (Set(ref _currentHit, value)) OnPropertyChanged(nameof(CurrentPosition)); } }
    public string CurrentPosition => _currentHit is null ? string.Empty : $"{FlatHits().TakeWhile(h => h != _currentHit).Count() + 1:N0} / {TotalHits:N0}";
    public string PreviewTitle { get => _previewTitle; set => Set(ref _previewTitle, value); }
    public string PreviewInfo { get => _previewInfo; set => Set(ref _previewInfo, value); }
    public bool ShowWelcome { get => _showWelcome; set => Set(ref _showWelcome, value); }
    public int SelectedTab { get => _selectedTab; set => Set(ref _selectedTab, value); }
    public bool ShowReplacementPreview
    {
        get => Settings.ShowReplacementPreview;
        set { Settings.ShowReplacementPreview = value; OnPropertyChanged(); }
    }

    /// <summary>Raised when the preview pane should show a document.</summary>
    public event Action<PreviewRequest?>? PreviewRequested;
    public event Action? FocusPairsRequested;
    public event Action<PairViewModel>? FocusPairRequested;

    // =========================================================================================
    // Commands
    // =========================================================================================
    public ICommand BrowseTargetCommand { get; }
    public ICommand BrowseOutputCommand { get; }
    public ICommand SetKindCommand { get; }
    public ICommand OpenRecentTargetCommand { get; }
    public ICommand NewListCommand { get; }
    public ICommand LoadListCommand { get; }
    public ICommand SaveListCommand { get; }
    public ICommand SaveListAsCommand { get; }
    public ICommand RenameListCommand { get; }
    public ICommand OpenSavedListCommand { get; }
    public ICommand ManageListsCommand { get; }
    public ICommand AddPairCommand { get; }
    public ICommand RemovePairCommand { get; }
    public ICommand DuplicatePairCommand { get; }
    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public ICommand ClearPairsCommand { get; }
    public ICommand FindAllCommand { get; }
    public ICommand FindNextCommand { get; }
    public ICommand FindPreviousCommand { get; }
    public ICommand ReplaceCommand { get; }
    public ICommand ReplaceAllCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand UndoCommand { get; }

    /// <summary>Every Replace / Replace All of this run of the application, so each can be undone exactly.</summary>
    public UndoJournal UndoJournal { get; } = new();
    public bool CanUndo => UndoJournal.CanUndo;
    public string UndoText => UndoJournal.Last is { } s ? $"Undo {s.Description} ({s.Files.Count} file{(s.Files.Count == 1 ? "" : "s")}, {s.Time:HH:mm})" : "Nothing to undo";
    public ICommand CopyCommandLineCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand AboutCommand { get; }
    public ICommand CheatSheetCommand { get; }
    public ICommand ClearResultsCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand RevealCommand { get; }
    public ICommand DismissWelcomeCommand { get; }
    public ICommand WelcomeNewCommand { get; }
    public ICommand WelcomeLoadCommand { get; }
    public ICommand WelcomeOpenCommand { get; }
    public ICommand ExitCommand { get; }

    // =========================================================================================
    // Target handling
    // =========================================================================================
    private void BrowseTarget()
    {
        string? path = null;
        if (Kind == TargetKind.Folder)
        {
            var dlg = new OpenFolderDialog { Title = "Choose the folder to search", Multiselect = false };
            if (Directory.Exists(TargetPath)) dlg.InitialDirectory = TargetPath;
            if (dlg.ShowDialog() == true) path = dlg.FolderName;
        }
        else
        {
            var dlg = new OpenFileDialog
            {
                Title = Kind == TargetKind.Archive ? "Choose an archive" : "Choose a file",
                Filter = Kind == TargetKind.Archive
                    ? "Archives|*.zip;*.7z;*.rar;*.tar;*.gz;*.tgz;*.jar;*.war;*.ear;*.apk;*.nupkg;*.vsix;*.docx;*.xlsx;*.pptx;*.odt;*.epub|All files|*.*"
                    : "All files|*.*",
                CheckFileExists = true,
            };
            if (File.Exists(TargetPath)) dlg.InitialDirectory = Path.GetDirectoryName(TargetPath);
            if (dlg.ShowDialog() == true) path = dlg.FileName;
        }
        if (path is not null) SetTarget(path, keepKind: true);
    }

    private void BrowseOutput()
    {
        if (Kind == TargetKind.Folder)
        {
            var dlg = new OpenFolderDialog { Title = "Choose the output folder" };
            if (dlg.ShowDialog() == true) OutputPath = dlg.FolderName;
        }
        else
        {
            var name = string.IsNullOrWhiteSpace(TargetPath) ? "output" : Path.GetFileNameWithoutExtension(TargetPath) + "_changed" + Path.GetExtension(TargetPath);
            var dlg = new SaveFileDialog { Title = "Save the changed copy as", FileName = name, Filter = "All files|*.*", OverwritePrompt = true };
            if (dlg.ShowDialog() == true) OutputPath = dlg.FileName;
        }
        UseOutput = true;
    }

    /// <summary>Sets a target (from browse, recent list or drag &amp; drop) and picks the right kind.</summary>
    public void SetTarget(string path, bool keepKind = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!keepKind || (Kind == TargetKind.Folder) != Directory.Exists(path))
        {
            Kind = Directory.Exists(path) ? TargetKind.Folder : ArchiveHandlers.IsArchive(path) ? TargetKind.Archive : TargetKind.File;
        }
        TargetPath = path;
        Settings.AddRecentTarget(path);
        RefreshRecent();
        ClearResults();
        Status = "Target selected";
        StatusDetail = path;
    }

    private void RefreshRecent()
    {
        RecentTargets.Clear();
        foreach (var t in Settings.RecentTargets) RecentTargets.Add(t);
    }

    // =========================================================================================
    // Lists
    // =========================================================================================
    private void NewList()
    {
        if (!ConfirmDiscard()) return;
        _loadingList = true;
        try
        {
            Pairs.Clear();
            ListName = "Untitled list";
            _listDescription = null;
            ListPath = null;
            Mode = ReplaceMode.Standard;
            MatchCase = true; WholeWord = false; Multiline = true; DotAll = false;
            AddPair();
        }
        finally { _loadingList = false; }
        IsDirty = false;
        Invalidate();
    }

    private bool LoadListFromFile()
    {
        if (!ConfirmDiscard()) return false;
        var dlg = new OpenFileDialog
        {
            Title = "Load a Find & Replace list",
            Filter = "Dv3 Find & Replace lists (*.dv3fr)|*.dv3fr|JSON files (*.json)|*.json|All files|*.*",
            InitialDirectory = Directory.Exists(AppPaths.DefaultListsFolder) ? AppPaths.DefaultListsFolder : null,
        };
        return dlg.ShowDialog() == true && TryLoadList(dlg.FileName, quiet: false, skipConfirm: true);
    }

    private bool OpenSaved(LibraryEntry entry)
    {
        if (!File.Exists(entry.Path))
        {
            if (Dialogs.Confirm("List not found", $"“{entry.Name}” is no longer at\n{entry.Path}\n\nRemove it from your saved lists?", "Remove", kind: DialogKind.Warning))
            {
                _library.Remove(entry.Path);
                RefreshLibrary();
            }
            return false;
        }
        return TryLoadList(entry.Path, quiet: false);
    }

    /// <summary>Loads a list file and applies its mode, options, pairs and filter defaults.</summary>
    public bool TryLoadList(string path, bool quiet, bool skipConfirm = false)
    {
        if (!skipConfirm && !quiet && !ConfirmDiscard()) return false;
        RuleList list;
        try { list = RuleListStore.Load(path); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            if (!quiet) Dialogs.Error("Could not load the list", ex.Message, path);
            return false;
        }

        _loadingList = true;
        try
        {
            Pairs.Clear();
            ListName = list.Name;
            _listDescription = list.Description;
            ListPath = Path.GetFullPath(path);
            Mode = list.Mode;
            MatchCase = list.Options.MatchCase;
            WholeWord = list.Options.WholeWord;
            Multiline = list.Options.Multiline;
            DotAll = list.Options.DotMatchesNewline;
            foreach (var p in list.Pairs) AttachPair(PairViewModel.From(p));
            if (Pairs.Count == 0) AddPair();
            if (list.Defaults is { } d)
            {
                if (d.Include is not null) Include = d.Include;
                if (d.Exclude is not null) Exclude = d.Exclude;
                if (d.Recurse is { } r) Recurse = r;
            }
        }
        finally { _loadingList = false; }

        IsDirty = false;
        ValidateAll();
        _library.Register(path, list);
        Settings.LastListPath = ListPath;
        RefreshLibrary();
        ClearResults();
        Status = $"List “{list.Name}” loaded";
        StatusDetail = $"{list.Mode} · {list.Pairs.Count} pair(s)";
        AddLog(new LogEntry(DateTime.Now, LogLevel.Info, $"Loaded list “{list.Name}” ({list.Mode}, {list.Pairs.Count} pairs) from {path}"));
        return true;
    }

    private bool SaveList(bool saveAs)
    {
        var path = ListPath;
        if (saveAs || path is null)
        {
            Directory.CreateDirectory(AppPaths.DefaultListsFolder);
            var dlg = new SaveFileDialog
            {
                Title = "Save the Find & Replace list",
                Filter = "Dv3 Find & Replace lists (*.dv3fr)|*.dv3fr",
                FileName = MakeFileName(ListName),
                InitialDirectory = path is not null ? Path.GetDirectoryName(path) : AppPaths.DefaultListsFolder,
                DefaultExt = RuleList.FileExtension,
            };
            if (dlg.ShowDialog() != true) return false;
            path = dlg.FileName;
            if (ListName == "Untitled list") _listName = Path.GetFileNameWithoutExtension(path);
        }

        var list = BuildRuleList();
        try
        {
            RuleListStore.Save(list, path!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error("Could not save the list", ex.Message, path);
            return false;
        }
        ListPath = Path.GetFullPath(path!);
        OnPropertyChanged(nameof(ListName));
        IsDirty = false;
        _library.Register(path!, list);
        Settings.LastListPath = ListPath;
        RefreshLibrary();
        Status = $"List “{list.Name}” saved";
        StatusDetail = path!;
        AddLog(new LogEntry(DateTime.Now, LogLevel.Success, $"Saved list “{list.Name}” to {path}"));
        return true;
    }

    private void RenameList()
    {
        var name = Dialogs.Prompt("Rename list", "Give this Find & Replace list a name:", ListName);
        if (!string.IsNullOrWhiteSpace(name)) ListName = name.Trim();
    }

    private void ManageLists()
    {
        var w = new ManageListsWindow(_library) { Owner = Application.Current.MainWindow };
        w.ShowDialog();
        RefreshLibrary();
        if (w.OpenRequested is { } entry) OpenSaved(entry);
    }

    private static string MakeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return (clean.Length == 0 ? "list" : clean) + RuleList.FileExtension;
    }

    private void RefreshLibrary()
    {
        SavedLists.Clear();
        foreach (var e in _library.Entries) SavedLists.Add(e);
        OnPropertyChanged(nameof(HasSavedLists));
    }

    /// <summary>Asks to save unsaved list changes. Returns false when the user cancels.</summary>
    public bool ConfirmDiscard()
    {
        if (!IsDirty || Pairs.All(p => p.IsEmpty)) return true;
        var answer = Dialogs.YesNoCancel("Save changes?", $"The list “{ListName}” has unsaved changes. Save them first?", "Save", "Don't save");
        return answer switch
        {
            "yes" => SaveList(false),
            "no" => true,
            _ => false,
        };
    }

    public RuleList BuildRuleList() => new()
    {
        Name = ListName,
        Description = _listDescription,
        Mode = Mode,
        Options = new RuleOptions { MatchCase = MatchCase, WholeWord = WholeWord, Multiline = Multiline, DotMatchesNewline = DotAll },
        Pairs = Pairs.Select(p => p.ToModel()).ToList(),
        Defaults = new ListDefaults { Include = Include, Exclude = Exclude, Recurse = Recurse },
    };

    // =========================================================================================
    // Pairs
    // =========================================================================================
    public PairViewModel AddPair(PairViewModel? after = null)
    {
        var p = new PairViewModel();
        AttachPair(p, after is null ? -1 : Pairs.IndexOf(after) + 1);
        SelectedPair = p;
        if (!_loadingList) FocusPairRequested?.Invoke(p);
        return p;
    }

    private void AttachPair(PairViewModel p, int index = -1)
    {
        p.Changed += () => { Validate(p); MarkDirty(); Invalidate(); };
        if (index < 0 || index > Pairs.Count) Pairs.Add(p); else Pairs.Insert(index, p);
    }

    private void RemovePair(PairViewModel? p)
    {
        if (p is null) return;
        var idx = Pairs.IndexOf(p);
        Pairs.Remove(p);
        if (Pairs.Count == 0) AddPair();
        else SelectedPair = Pairs[Math.Clamp(idx, 0, Pairs.Count - 1)];
        Invalidate();
    }

    private void DuplicatePair(PairViewModel? p)
    {
        if (p is null) return;
        var copy = PairViewModel.From(p.ToModel());
        AttachPair(copy, Pairs.IndexOf(p) + 1);
        SelectedPair = copy;
        Invalidate();
    }

    private void Move(PairViewModel? p, int delta)
    {
        if (p is null) return;
        var i = Pairs.IndexOf(p);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= Pairs.Count) return;
        Pairs.Move(i, j);
        Invalidate();
    }

    private void ClearPairs()
    {
        if (!Dialogs.Confirm("Clear all pairs?", "Every Find / Replace pair in this list will be removed.", "Clear", kind: DialogKind.Warning)) return;
        Pairs.Clear();
        AddPair();
    }

    private void Renumber()
    {
        for (var i = 0; i < Pairs.Count; i++) Pairs[i].Number = i + 1;
    }

    private void Validate(PairViewModel p) =>
        p.Error = MatcherFactory.Validate(Mode, BuildRuleList().Options, p.ToModel());

    private void ValidateAll()
    {
        foreach (var p in Pairs) Validate(p);
    }

    private void MarkDirty()
    {
        if (!_loadingList) IsDirty = true;
    }

    // =========================================================================================
    // Session
    // =========================================================================================
    private JobSpec BuildSpec() => new()
    {
        TargetPath = TargetPath,
        Kind = Kind,
        Include = string.IsNullOrWhiteSpace(Include) ? "*" : Include,
        Exclude = Exclude,
        Recurse = Recurse,
        OutputPath = UseOutput && !string.IsNullOrWhiteSpace(OutputPath) ? OutputPath : null,
        CopyUnchangedToOutput = CopyUnchanged,
        Backup = Backup,
        PreserveTimestamps = PreserveTimestamps,
        IncludeBinary = IncludeBinary,
        IncludeHidden = IncludeHidden,
        ForcedEncoding = ForcedEncoding == AutoEncoding ? null : ForcedEncoding,
        MaxFileSizeBytes = Settings.MaxFileSizeMb * 1024L * 1024L,
        SevenZipPath = Settings.SevenZipPath,
        RarPath = Settings.RarPath,
    };

    private string CurrentKey()
    {
        var spec = BuildSpec();
        var rules = BuildRuleList();
        rules.Name = string.Empty;
        rules.Defaults = null;
        return JsonSerializer.Serialize(spec, RuleListStore.Json) + JsonSerializer.Serialize(rules, RuleListStore.Json);
    }

    private void Invalidate()
    {
        if (_resultsKey is not null && Results.Count > 0) ResultsStale = CurrentKey() != _resultsKey;
    }

    /// <summary>Returns a session for the current settings (re-using it while nothing changed).</summary>
    private ChangeSession? GetSession()
    {
        if (!HasTarget)
        {
            Dialogs.Info("Choose a target first", "Pick a file, a folder or an archive on the left (or drag one onto the window).");
            return null;
        }
        if (UseOutput && string.IsNullOrWhiteSpace(OutputPath))
        {
            Dialogs.Info("Choose an output location", "“Write to” is selected but no output location is set. Choose one or switch to “Change in place”.");
            return null;
        }
        if (!Pairs.Any(p => p.Enabled && !p.IsEmpty))
        {
            Dialogs.Info("Nothing to find", "Add at least one Find / Replace pair.");
            FocusPairsRequested?.Invoke();
            return null;
        }

        var key = CurrentKey();
        if (_session is not null && key == _sessionKey) return _session;
        try
        {
            var s = new ChangeSession(BuildSpec(), BuildRuleList(), UndoJournal);
            s.Logged += e => Application.Current.Dispatcher.BeginInvoke(() => AddLog(e));
            _session = s;
            _sessionKey = key;
            return s;
        }
        catch (RuleCompileException ex)
        {
            var pair = Pairs.Where(p => p.Enabled && !p.IsEmpty).ElementAtOrDefault(0);
            var target = Pairs.FirstOrDefault(p => p.Number == ex.PairIndex + 1);
            if (target is not null) { target.Error = ex.Message; SelectedPair = target; FocusPairRequested?.Invoke(target); }
            Dialogs.Warning("Please check the pair", ex.Message);
            _ = pair;
        }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException or IOException)
        {
            Dialogs.Warning("Cannot use this target", ex.Message);
        }
        return null;
    }

    // =========================================================================================
    // Find
    // =========================================================================================
    private async Task<bool> FindAllAsync(bool quiet = false)
    {
        var session = GetSession();
        if (session is null) return false;
        var key = _sessionKey;

        BeginWork("Searching…");
        try
        {
            var progress = new Progress<ProgressInfo>(ReportProgress);
            var report = await session.FindAllAsync(progress, _cts!.Token);
            ShowResults(report.Items);
            _resultsKey = key;
            ResultsStale = false;

            foreach (var p in Pairs) p.HitCount = null;
            foreach (var g in report.Items.SelectMany(i => i.Hits).GroupBy(h => h.PairIndex))
                if (Pairs.ElementAtOrDefault(g.Key) is { } pvm) pvm.HitCount = g.Count();
            foreach (var p in Pairs.Where(p => p.Enabled && !p.IsEmpty && p.HitCount is null)) p.HitCount = 0;

            if (report.Cancelled) SetStatus(LogLevel.Warning, "Search cancelled", "");
            else if (report.TotalHits == 0)
                SetStatus(LogLevel.Info, "No matches", $"{report.ItemsScanned:N0} file(s) searched in {report.Elapsed.TotalSeconds:0.00}s");
            else
                SetStatus(LogLevel.Success, $"{report.TotalHits:N0} match{(report.TotalHits == 1 ? "" : "es")} in {report.Items.Count:N0} file{(report.Items.Count == 1 ? "" : "s")}",
                    $"{report.ItemsScanned:N0} file(s) searched in {report.Elapsed.TotalSeconds:0.00}s");
            if (!quiet && report.TotalHits > 0 && CurrentHit is null) SelectedTab = 0;
            return !report.Cancelled;
        }
        finally { EndWork(); }
    }

    private void ShowResults(IEnumerable<ItemHits> items)
    {
        CurrentHit = null;
        Results.Clear();
        var list = items.ToList();
        foreach (var i in list)
        {
            var vm = new ResultFileViewModel(i) { IsExpanded = list.Count <= 25 };
            vm.SelectedChanged += _ => _ = ShowPreviewAsync(vm.Item, null);
            Results.Add(vm);
        }
        TotalHits = Results.Sum(r => r.Count);
        OnPropertyChanged(nameof(ResultsHeader));
        if (Results.Count == 0) PreviewRequested?.Invoke(null);
    }

    private IEnumerable<ResultHitViewModel> FlatHits() => Results.SelectMany(r => r.Children);

    private async Task FindNextAsync(int direction)
    {
        if (Results.Count == 0 || ResultsStale || _resultsKey is null || CurrentKey() != _resultsKey)
        {
            if (!await FindAllAsync(quiet: true)) return;
            if (Results.Count == 0) return;
            SelectHit(direction > 0 ? FlatHits().First() : FlatHits().Last());
            return;
        }
        var all = FlatHits().ToList();
        if (all.Count == 0) { SetStatus(LogLevel.Info, "No matches", ""); return; }
        var idx = CurrentHit is null ? -1 : all.IndexOf(CurrentHit);
        int next;
        if (idx < 0) next = direction > 0 ? 0 : all.Count - 1;
        else
        {
            next = idx + direction;
            if (next >= all.Count || next < 0)
            {
                next = direction > 0 ? 0 : all.Count - 1;
                SetStatus(LogLevel.Info, direction > 0 ? "Wrapped to the first match" : "Wrapped to the last match", "");
            }
        }
        SelectHit(all[next]);
    }

    private void SelectHit(ResultHitViewModel hit)
    {
        hit.Parent.IsExpanded = true;
        hit.IsSelected = true; // triggers OnHitSelected
        if (CurrentHit != hit) OnHitSelected(hit);
    }

    private void OnHitSelected(ResultHitViewModel hit)
    {
        if (CurrentHit is { } old && old != hit) old.IsSelected = false;
        CurrentHit = hit;
        _ = ShowPreviewAsync(hit.Parent.Item, hit.Hit);
    }

    private async Task ShowPreviewAsync(ItemRef item, Hit? current, bool forceReload = false)
    {
        var version = ++_previewVersion;
        try
        {
            if (forceReload || _previewDoc is null || _previewItem != item)
            {
                var session = _session;
                if (session is null) return;
                PreviewTitle = item.FileName;
                PreviewInfo = "Loading…";
                var doc = await session.LoadDocumentAsync(item);
                if (version != _previewVersion) return;
                _previewItem = item;
                _previewDoc = doc;
            }
            if (_previewDoc is null) { PreviewRequested?.Invoke(null); return; }
            var file = Results.FirstOrDefault(r => r.Item == item);
            var hits = file?.Children.Select(c => c.Hit).ToList() ?? new List<Hit>();
            PreviewTitle = item.FileName;
            PreviewInfo = $"{_previewDoc.EncodingLabel}   ·   {_previewDoc.LineEndings}   ·   {FormatSize(_previewDoc.ByteLength)}" +
                          (hits.Count > 0 ? $"   ·   {hits.Count:N0} match{(hits.Count == 1 ? "" : "es")}" : "");
            PreviewRequested?.Invoke(new PreviewRequest(item, _previewDoc, hits, current));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            PreviewInfo = "Cannot preview: " + ex.Message;
        }
    }

    // =========================================================================================
    // Replace
    // =========================================================================================
    private async Task ReplaceCurrentAsync()
    {
        if (CurrentHit is null || ResultsStale || _resultsKey is null || CurrentKey() != _resultsKey)
        {
            await FindNextAsync(+1);
            if (CurrentHit is not null) SetStatus(LogLevel.Info, "Match selected", "Press Replace again to change it, or Find Next to skip it.");
            return;
        }
        var session = GetSession();
        if (session is null) return;

        var hit = CurrentHit;
        var file = hit.Parent;
        var indexInFile = file.Children.IndexOf(hit);
        var fileIndex = Results.IndexOf(file);

        BeginWork("Replacing…", indeterminate: true);
        try
        {
            var result = await session.ReplaceOneAsync(hit.Hit, _cts!.Token);
            if (result.Refreshed is { } refreshed)
            {
                file.Reset(refreshed.Hits);
                file.UpdateInfo(refreshed.Info);
            }
            CurrentHit = null;

            if (file.Children.Count == 0)
            {
                Results.Remove(file);
            }
            TotalHits = Results.Sum(r => r.Count);
            OnPropertyChanged(nameof(ResultsHeader));
            _resultsKey = CurrentKey();

            SetStatus(result.Replaced ? LogLevel.Success : LogLevel.Warning, result.Replaced ? "Replaced 1 match" : "Not replaced", result.Message);

            // Move on to the next match.
            ResultHitViewModel? next = null;
            if (file.Children.Count > 0 && Results.Contains(file))
                next = file.Children[Math.Min(indexInFile, file.Children.Count - 1)];
            else if (Results.Count > 0)
                next = Results[Math.Min(fileIndex, Results.Count - 1)].Children.FirstOrDefault();

            if (next is not null)
            {
                await ShowPreviewAsync(next.Parent.Item, next.Hit, forceReload: true);
                SelectHit(next);
            }
            else
            {
                if (Results.Contains(file)) await ShowPreviewAsync(file.Item, null, forceReload: true);
                else { _previewDoc = null; PreviewRequested?.Invoke(null); PreviewTitle = "Preview"; PreviewInfo = "All matches replaced."; }
            }
        }
        finally { EndWork(); }
    }

    private async Task ReplaceAllAsync()
    {
        var session = GetSession();
        if (session is null) return;

        var where = session.OutputRoot is not null
            ? $"Changed copies go to:\n{session.OutputRoot}\nThe target itself is not modified."
            : Backup == BackupMode.None
                ? "Files are changed in place WITHOUT a backup."
                : $"Files are changed in place. {BackupHint}";
        var detail = $"Target:  {session.RootPath}\nKind:    {session.Kind}\nMode:    {Mode}\nPairs:   {Pairs.Count(p => p.Enabled && !p.IsEmpty)}" +
                     (session.Kind != TargetKind.File ? $"\nFilter:  {Include}{(string.IsNullOrWhiteSpace(Exclude) ? "" : $"  (excluding {Exclude})")}" : "");
        if (Settings.ConfirmReplaceAll)
        {
            var (ok, dontAsk) = Dialogs.ConfirmWithCheck("Replace all matches?", where, "Replace All", "Don't ask me again", detail);
            if (!ok) return;
            if (dontAsk) Settings.ConfirmReplaceAll = false;
        }

        BeginWork("Replacing…");
        ReplaceReport report;
        try
        {
            report = await session.ReplaceAllAsync(new Progress<ProgressInfo>(ReportProgress), _cts!.Token);
        }
        finally { EndWork(); }

        _previewDoc = null;
        var summary = $"{report.TotalReplacements:N0} replacement{(report.TotalReplacements == 1 ? "" : "s")} in {report.Changed.Count:N0} file{(report.Changed.Count == 1 ? "" : "s")}";
        SetStatus(report.Errors > 0 ? LogLevel.Warning : report.Changed.Count > 0 ? LogLevel.Success : LogLevel.Info, summary,
            $"{report.ItemsScanned:N0} file(s) processed in {report.Elapsed.TotalSeconds:0.00}s" + (report.Errors > 0 ? $" · {report.Errors} error(s)" : ""));

        var sb = new StringBuilder();
        foreach (var c in report.Changed.Take(40)) sb.AppendLine($"{c.Replacements,6:N0}  {c.Item.RelativeDisplay}");
        if (report.Changed.Count > 40) sb.AppendLine($"   … and {report.Changed.Count - 40:N0} more");
        foreach (var b in report.Backups) sb.AppendLine().Append("Backup: ").Append(b);
        if (session.OutputRoot is not null && report.Changed.Count > 0) sb.AppendLine().Append("Output: ").Append(session.OutputRoot);

        if (report.Errors > 0)
            Dialogs.Warning("Finished with problems", $"{summary}. {report.Errors} file(s) could not be changed – see the Activity tab for details.", sb.ToString().Trim());
        else if (report.Changed.Count == 0)
            Dialogs.Info("Nothing to replace", "No matches were found, so nothing was changed.");
        else
            Dialogs.Success("Replace complete", summary + ".", sb.ToString().Trim());

        if (report.Errors > 0) SelectedTab = 1;
        // Refresh results so what is left (if anything) is shown.
        await FindAllAsync(quiet: true);
    }

    private async Task UndoAsync()
    {
        var step = UndoJournal.Last;
        if (step is null) return;
        BeginWork("Undoing…", indeterminate: true);
        UndoResult? result;
        try
        {
            result = await UndoJournal.UndoAsync(force: false, _cts!.Token);
            if (result is { Blocked: true })
            {
                EndWork();
                var list = string.Join("\n", result.Conflicts.Take(20)) + (result.Conflicts.Count > 20 ? $"\n… and {result.Conflicts.Count - 20} more" : "");
                if (!Dialogs.Confirm("Files changed since then",
                        $"{result.Conflicts.Count} file(s) were changed again after “{step.Description}”. Undoing puts back the content from before that " +
                        "operation and discards those later changes.", "Undo anyway", list, DialogKind.Warning))
                    return;
                BeginWork("Undoing…", indeterminate: true);
                result = await UndoJournal.UndoAsync(force: true, _cts!.Token);
            }
        }
        finally { EndWork(); }
        if (result is null) return;

        _session = null;            // output-copy mappings may have changed
        _sessionKey = null;
        _previewDoc = null;
        var what = $"{result.Restored:N0} file(s) restored" + (result.Removed > 0 ? $", {result.Removed:N0} created copy(ies) removed" : "");
        foreach (var f in step.Files) AddLog(new LogEntry(DateTime.Now, LogLevel.Info, f.Snapshot is null ? "Removed (undo)." : "Restored (undo).", new ItemRef(f.Path, null, f.Path)));
        if (result.Errors.Count > 0)
        {
            SetStatus(LogLevel.Warning, "Undo incomplete", what);
            Dialogs.Warning("Undo incomplete", $"{what}. {result.Errors.Count} file(s) could not be restored – the step was kept so you can try again.",
                string.Join("\n", result.Errors));
        }
        else
        {
            SetStatus(LogLevel.Success, $"Undone: {step.Description}", what + ". Backups made by that operation were left in place.");
        }
        if (_resultsKey is not null)
        {
            var (status, detail, level) = (Status, StatusDetail, StatusLevel);
            await FindAllAsync(quiet: true);
            SetStatus(level, status, detail);               // keep the undo message visible
        }
    }

    // =========================================================================================
    // Progress / status / log
    // =========================================================================================
    private void BeginWork(string status, bool indeterminate = false)
    {
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        IsBusy = true;
        Indeterminate = true;
        Progress = 0;
        Status = status;
        StatusDetail = string.Empty;
        StatusLevel = LogLevel.Info;
        _ = indeterminate;
    }

    private void EndWork()
    {
        IsBusy = false;
        Indeterminate = false;
        Progress = 0;
    }

    private void ReportProgress(ProgressInfo p)
    {
        if (p.Total <= 1) { Indeterminate = true; return; }
        Indeterminate = false;
        Progress = 100.0 * p.Done / p.Total;
        StatusDetail = $"{p.Done:N0} / {p.Total:N0}  ·  {p.Current}";
    }

    private void SetStatus(LogLevel level, string status, string detail)
    {
        StatusLevel = level;
        Status = status;
        StatusDetail = detail;
    }

    private void AddLog(LogEntry e)
    {
        Log.Insert(0, new LogItemViewModel(e));
        if (Log.Count > 5000) Log.RemoveAt(Log.Count - 1);
        OnPropertyChanged(nameof(LogBadge));
    }

    private void ClearResults()
    {
        Results.Clear();
        CurrentHit = null;
        TotalHits = 0;
        _resultsKey = null;
        ResultsStale = false;
        _previewDoc = null;
        _previewItem = null;
        foreach (var p in Pairs) p.HitCount = null;
        PreviewTitle = "Preview";
        PreviewInfo = string.Empty;
        PreviewRequested?.Invoke(null);
        OnPropertyChanged(nameof(ResultsHeader));
    }

    // =========================================================================================
    // Misc
    // =========================================================================================
    private void CopyCommandLine()
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";
        var sb = new StringBuilder("dv3fc ");
        sb.Append(Q(string.IsNullOrWhiteSpace(TargetPath) ? "<target>" : TargetPath));
        sb.Append(" --kind ").Append(Kind.ToString().ToLowerInvariant());
        if (Kind != TargetKind.File)
        {
            sb.Append(" -i ").Append(Q(string.IsNullOrWhiteSpace(Include) ? "*" : Include));
            if (!string.IsNullOrWhiteSpace(Exclude)) sb.Append(" -x ").Append(Q(Exclude));
            if (Kind == TargetKind.Folder) sb.Append(Recurse ? " -s" : " --no-recurse");
        }
        if (ListPath is not null && !IsDirty)
        {
            sb.Append(" -l ").Append(Q(ListPath));
        }
        else
        {
            sb.Append(" -m ").Append(Mode.ToString().ToLowerInvariant());
            foreach (var p in Pairs.Where(p => p.Enabled && !p.IsEmpty))
                sb.Append(" -f ").Append(Q(p.Find)).Append(" -r ").Append(Q(p.Replace));
            if (!MatchCase) sb.Append(" --ignore-case");
            if (WholeWord) sb.Append(" -w");
            if (Mode == ReplaceMode.Regex && !Multiline) sb.Append(" --no-multiline");
            if (Mode == ReplaceMode.Regex && DotAll) sb.Append(" --dotall");
        }
        if (UseOutput && !string.IsNullOrWhiteSpace(OutputPath))
        {
            sb.Append(" -o ").Append(Q(OutputPath));
            if (CopyUnchanged) sb.Append(" --copy-unchanged");
        }
        else if (Backup != BackupMode.Changed) sb.Append(" --backup ").Append(Backup.ToString().ToLowerInvariant());
        if (!PreserveTimestamps) sb.Append(" --touch");
        if (IncludeBinary) sb.Append(" --binary");
        if (IncludeHidden) sb.Append(" --hidden");
        if (ForcedEncoding != AutoEncoding) sb.Append(" --encoding ").Append(ForcedEncoding);

        var cmd = sb.ToString();
        try { Clipboard.SetText(cmd); } catch (System.Runtime.InteropServices.ExternalException) { }
        Dialogs.Info("Command line copied", "This command performs the same Replace All from a terminal or a script (add --find-only to preview first):", cmd);
    }

    private void OpenSettings()
    {
        var w = new SettingsWindow(Settings) { Owner = Application.Current.MainWindow };
        if (w.ShowDialog() == true)
        {
            Settings.Save();
            _session = null;
            _sessionKey = null;
        }
    }

    private void ShowCheatSheet()
    {
        Dialogs.Info("Cheat sheet", "How each mode reads the Find and Replace fields:",
            "STANDARD\n  Literal text, exactly as typed.\n\n" +
            "EXTENDED\n  " + EscapeSequences.Help.Replace("\n", "\n  ") + "\n\n" +
            "REGEX (.NET)\n  .  any char   \\d digit   \\w word   \\s space   \\b boundary\n  ^ $ line start/end   (…) group   (?<name>…)   (?=…) look-ahead\n  Replace: $1  ${name}  $0 (whole match)  $$ (a $)  \\n \\r \\t\n\n" +
            "XPATH\n  //add[@key='Server']/@value   attribute value\n  /configuration/appSettings    element content\n  //item/text()                  text node\n  //ns:Version                   default namespace (prefix ns)\n  Replace: new value, {value} = current value\n\n" +
            "FILTERS\n  *.config;*.xml     several patterns\n  *name*.*          name contains\n  conf/*.json       path pattern\n  Exclude bin/;obj/ skip folders");
    }

    private static void Reveal(object? p)
    {
        var path = p switch
        {
            ResultFileViewModel f => f.Item.ContainerPath,
            ResultHitViewModel h => h.Parent.Item.ContainerPath,
            string s => s,
            _ => null,
        };
        if (path is null) return;
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1048576.0:0.##} MB",
    };

    private void ApplySettings()
    {
        _targetPath = Settings.TargetPath ?? string.Empty;
        _kind = Settings.TargetKind == TargetKind.Auto ? TargetKind.File : Settings.TargetKind;
        _include = Settings.Include;
        _exclude = Settings.Exclude;
        _recurse = Settings.Recurse;
        _useOutput = Settings.UseOutput;
        _outputPath = Settings.OutputPath ?? string.Empty;
        _copyUnchanged = Settings.CopyUnchanged;
        _backup = Settings.Backup;
        _preserveTimestamps = Settings.PreserveTimestamps;
        _includeBinary = Settings.IncludeBinary;
        _includeHidden = Settings.IncludeHidden;
        _encoding = Settings.ForcedEncoding ?? AutoEncoding;
        RefreshRecent();
    }

    /// <summary>Stores the current UI state (called when the window closes).</summary>
    public void SaveState()
    {
        Settings.TargetPath = TargetPath;
        Settings.TargetKind = Kind;
        Settings.Include = Include;
        Settings.Exclude = Exclude;
        Settings.Recurse = Recurse;
        Settings.UseOutput = UseOutput;
        Settings.OutputPath = OutputPath;
        Settings.CopyUnchanged = CopyUnchanged;
        Settings.Backup = Backup;
        Settings.PreserveTimestamps = PreserveTimestamps;
        Settings.IncludeBinary = IncludeBinary;
        Settings.IncludeHidden = IncludeHidden;
        Settings.ForcedEncoding = ForcedEncoding == AutoEncoding ? null : ForcedEncoding;
        Settings.LastListPath = ListPath;
        Settings.Save();
    }
}
