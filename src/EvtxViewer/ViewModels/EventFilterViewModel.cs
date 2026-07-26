using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using EvtxViewer.Core;
using EvtxViewer.Models;

namespace EvtxViewer.ViewModels;

public sealed class EventFilterViewModel : ViewModelBase, IDisposable
{
    private readonly Action _refresh;
    private readonly Func<bool> _shouldAutoApply;
    private readonly DispatcherTimer _searchDebounce = new()
    {
        Interval = TimeSpan.FromMilliseconds(300),
        IsEnabled = false
    };
    private string _searchText = string.Empty;
    private string _excludeText = string.Empty;
    private string _idFilterText = string.Empty;
    private string _excludeIdFilterText = string.Empty;
    private string _providerFilterText = string.Empty;
    private int _minOccurrences;
    private string? _appliedPresetFilterIds;
    private string? _appliedPresetProviders;
    private FilterSnapshot? _undoSnapshot;
    private bool _updating;

    public EventFilterViewModel(Action refresh, Func<bool> shouldAutoApply)
    {
        _refresh = refresh;
        _shouldAutoApply = shouldAutoApply;
        _searchDebounce.Tick += OnSearchDebounceTick;
        Severities =
        [
            new(EventSeverity.Critical, true, _ => RefreshOnSeverityChange()),
            new(EventSeverity.Error, true, _ => RefreshOnSeverityChange()),
            new(EventSeverity.Warning, true, _ => RefreshOnSeverityChange()),
            new(EventSeverity.Information, true, _ => RefreshOnSeverityChange()),
            new(EventSeverity.Verbose, true, _ => RefreshOnSeverityChange())
        ];
        ApplyCommand = new RelayCommand(_ => _refresh());
        ClearCommand = new RelayCommand(_ => Clear());
        UndoCommand = new RelayCommand(_ => Undo(), _ => _undoSnapshot is not null);
    }

    public ObservableCollection<SeverityToggle> Severities { get; }
    public ICommand ApplyCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand UndoCommand { get; }

    public string SearchText { get => _searchText; set => SetAndSchedule(ref _searchText, value); }
    public string ExcludeText { get => _excludeText; set => SetAndSchedule(ref _excludeText, value); }
    public string IdFilterText { get => _idFilterText; set => SetAndSchedule(ref _idFilterText, value); }
    public string ExcludeIdFilterText { get => _excludeIdFilterText; set => SetAndSchedule(ref _excludeIdFilterText, value); }
    public string ProviderFilterText { get => _providerFilterText; set => SetAndSchedule(ref _providerFilterText, value); }
    public int MinOccurrences { get => _minOccurrences; set => SetAndSchedule(ref _minOccurrences, value); }

    public EventFilter BuildFilter()
    {
        var severities = Severities.Where(toggle => toggle.IsChecked)
            .Select(toggle => toggle.Severity)
            .ToHashSet();
        HashSet<string>? providers = null;
        if (!string.IsNullOrWhiteSpace(ProviderFilterText))
            providers = ProviderFilterText.Split(',', ';')
                .Select(value => value.Trim())
                .Where(value => value.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new EventFilter
        {
            SearchText = SearchText ?? string.Empty,
            ExcludeText = ExcludeText ?? string.Empty,
            EventIds = EventFilter.ParseIds(IdFilterText),
            ExcludeEventIds = EventFilter.ParseIds(ExcludeIdFilterText),
            Severities = severities.Count == EventLevel.AllSeverities.Count ? null : severities,
            Providers = providers
        };
    }

    public void ApplyPreset(string? filterIds, IReadOnlyCollection<string>? providerAliases = null)
    {
        _updating = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(filterIds))
            {
                IdFilterText = filterIds;
                _appliedPresetFilterIds = filterIds;
            }
            else
            {
                if (_appliedPresetFilterIds == IdFilterText)
                    IdFilterText = string.Empty;
                _appliedPresetFilterIds = null;
            }

            var providers = providerAliases is { Count: > 0 }
                ? string.Join(',', providerAliases)
                : null;
            if (providers is not null)
            {
                ProviderFilterText = providers;
                _appliedPresetProviders = providers;
            }
            else
            {
                if (_appliedPresetProviders == ProviderFilterText)
                    ProviderFilterText = string.Empty;
                _appliedPresetProviders = null;
            }
        }
        finally
        {
            _updating = false;
        }
    }

    internal void ApplyAnalysisSelection(AnalysisPresetSelection selection)
    {
        var eventIds = selection.Rules.SelectMany(rule => rule.EventIds)
            .Distinct()
            .Order()
            .Select(id => id.ToString())
            .ToArray();
        var providers = selection.Rules.SelectMany(rule => rule.ProviderAliases)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        ApplyPreset(eventIds.Length == 0 ? null : string.Join(',', eventIds), providers);
    }

    public void FilterById(EventIdCount eventId)
    {
        SnapshotForUndo();
        IdFilterText = eventId.EventId.ToString();
    }

    public void Dispose()
    {
        _searchDebounce.Stop();
        _searchDebounce.Tick -= OnSearchDebounceTick;
    }

    private void SetAndSchedule<T>(ref T field, T value)
    {
        if (Set(ref field, value))
            ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        if (_updating || !_shouldAutoApply())
            return;
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void RefreshOnSeverityChange()
    {
        if (!_updating && _shouldAutoApply())
            _refresh();
    }

    private void OnSearchDebounceTick(object? sender, EventArgs eventArgs)
    {
        _searchDebounce.Stop();
        _refresh();
    }

    private void Clear()
    {
        _updating = true;
        try
        {
            _searchDebounce.Stop();
            SearchText = string.Empty;
            ExcludeText = string.Empty;
            IdFilterText = string.Empty;
            ExcludeIdFilterText = string.Empty;
            ProviderFilterText = string.Empty;
            MinOccurrences = 0;
            _appliedPresetFilterIds = null;
            _appliedPresetProviders = null;
            foreach (var toggle in Severities)
                toggle.IsChecked = true;
        }
        finally
        {
            _updating = false;
        }
        _undoSnapshot = null;
        CommandManager.InvalidateRequerySuggested();
        _refresh();
    }

    private void SnapshotForUndo()
    {
        _undoSnapshot = new FilterSnapshot
        {
            SearchText = SearchText,
            ExcludeText = ExcludeText,
            IdFilterText = IdFilterText,
            ExcludeIdFilterText = ExcludeIdFilterText,
            ProviderFilterText = ProviderFilterText,
            MinOccurrences = MinOccurrences,
            Severities = Severities.Select(toggle => toggle.IsChecked).ToArray()
        };
        CommandManager.InvalidateRequerySuggested();
    }

    private void Undo()
    {
        if (_undoSnapshot is not { } snapshot)
            return;

        _updating = true;
        try
        {
            _searchDebounce.Stop();
            SearchText = snapshot.SearchText;
            ExcludeText = snapshot.ExcludeText;
            IdFilterText = snapshot.IdFilterText;
            ExcludeIdFilterText = snapshot.ExcludeIdFilterText;
            ProviderFilterText = snapshot.ProviderFilterText;
            MinOccurrences = snapshot.MinOccurrences;
            _appliedPresetFilterIds = null;
            _appliedPresetProviders = null;
            for (var index = 0; index < Severities.Count && index < snapshot.Severities.Length; index++)
                Severities[index].IsChecked = snapshot.Severities[index];
        }
        finally
        {
            _updating = false;
        }
        _undoSnapshot = null;
        CommandManager.InvalidateRequerySuggested();
        _refresh();
    }
}
