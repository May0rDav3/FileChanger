using System.Collections.ObjectModel;
using System.IO;
using Dv3.FileChanger.App.Infrastructure;
using Dv3.FileChanger.Core.Models;
using Dv3.FileChanger.Core.Text;

namespace Dv3.FileChanger.App.ViewModels;

public sealed class PairViewModel : ObservableObject
{
    private bool _enabled = true;
    private string _find = string.Empty;
    private string _replace = string.Empty;
    private string? _note;
    private int _number;
    private string? _error;
    private int? _hitCount;
    private bool _isSelected;

    public event Action? Changed;

    public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) Changed?.Invoke(); } }
    public string Find { get => _find; set { if (Set(ref _find, value ?? string.Empty)) { Changed?.Invoke(); OnPropertyChanged(nameof(IsEmpty)); } } }
    public string Replace { get => _replace; set { if (Set(ref _replace, value ?? string.Empty)) Changed?.Invoke(); } }
    public string? Note { get => _note; set { if (Set(ref _note, value)) Changed?.Invoke(); } }
    public int Number { get => _number; set => Set(ref _number, value); }
    public string? Error { get => _error; set { if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrEmpty(_error);
    public int? HitCount { get => _hitCount; set { if (Set(ref _hitCount, value)) OnPropertyChanged(nameof(HitLabel)); } }
    public string? HitLabel => _hitCount is { } n ? (n == 1 ? "1 hit" : $"{n:N0} hits") : null;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public bool IsEmpty => string.IsNullOrEmpty(_find);

    public RulePair ToModel() => new() { Enabled = Enabled, Find = Find, Replace = Replace, Note = string.IsNullOrWhiteSpace(Note) ? null : Note };

    public static PairViewModel From(RulePair p) => new() { _enabled = p.Enabled, _find = p.Find ?? string.Empty, _replace = p.Replace ?? string.Empty, _note = p.Note };
}

public sealed class ResultFileViewModel : ObservableObject
{
    private bool _isExpanded;
    private bool _isSelected;

    public ResultFileViewModel(ItemHits hits)
    {
        Item = hits.Item;
        Info = hits.Info;
        Reset(hits.Hits);
    }

    public ItemRef Item { get; }
    public TextInfo Info { get; private set; }
    public ObservableCollection<ResultHitViewModel> Children { get; } = new();

    public string Name => Item.FileName;
    public string Location
    {
        get
        {
            var rel = Item.RelativeDisplay.Replace('\\', '/');
            var idx = rel.LastIndexOf('/');
            var folder = idx > 0 ? rel[..idx] : string.Empty;
            return Item.IsArchiveEntry ? $"{Path.GetFileName(Item.ContainerPath)} › {folder}".TrimEnd(' ', '›') : folder;
        }
    }
    public bool IsArchiveEntry => Item.IsArchiveEntry;
    public int Count => Children.Count;
    public string CountLabel => Children.Count >= Core.Engine.ChangeSession.MaxHitsPerItem ? $"{Children.Count:N0}+" : Children.Count.ToString("N0");
    public string EncodingLabel => Info.EncodingLabel;

    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool IsSelected { get => _isSelected; set { if (Set(ref _isSelected, value) && value) SelectedChanged?.Invoke(this); } }

    public event Action<object>? SelectedChanged;

    public void Reset(IEnumerable<Hit> hits)
    {
        Children.Clear();
        foreach (var h in hits) Children.Add(new ResultHitViewModel(h, this));
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountLabel));
    }

    public void UpdateInfo(TextInfo info)
    {
        Info = info;
        OnPropertyChanged(nameof(EncodingLabel));
    }
}

public sealed class ResultHitViewModel(Hit hit, ResultFileViewModel parent) : ObservableObject
{
    private bool _isSelected;
    private bool _isExpanded;

    public Hit Hit { get; } = hit;
    public ResultFileViewModel Parent { get; } = parent;
    public string Location => $"{Hit.Line}:{Hit.Column}";
    public string PairLabel => $"#{Hit.PairIndex + 1}";
    public string MatchVisual => EscapeSequences.Visualize(Hit.MatchText, 300);
    public bool IsSelected { get => _isSelected; set { if (Set(ref _isSelected, value) && value) Parent_SelectedChanged(); } }
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public ObservableCollection<object> Children { get; } = new();

    public static event Action<ResultHitViewModel>? AnySelected;
    private void Parent_SelectedChanged() => AnySelected?.Invoke(this);
}

public sealed class LogItemViewModel(LogEntry entry)
{
    public LogEntry Entry { get; } = entry;
    public string Time => Entry.Time.ToString("HH:mm:ss");
    public LogLevel Level => Entry.Level;
    public string Message => Entry.Message;
    public string? Item => Entry.Item?.Display;
    public string Glyph => Entry.Level switch
    {
        LogLevel.Success => "\uE73E",
        LogLevel.Warning => "\uE7BA",
        LogLevel.Error => "\uEA39",
        _ => "\uE946",
    };
}
