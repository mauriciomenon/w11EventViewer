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
    private AnalysisPresetSelection? _analysisSelection;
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
        ClearAnalysisSelectionCommand = new RelayCommand(
            _ => ClearAnalysisSelection(),
            _ => HasAnalysisSelection);
        UndoCommand = new RelayCommand(_ => Undo(), _ => _undoSnapshot is not null);
    }

    public ObservableCollection<SeverityToggle> Severities { get; }
    public ICommand ApplyCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand ClearAnalysisSelectionCommand { get; }
    public ICommand UndoCommand { get; }

    public string SearchText { get => _searchText; set => SetAndSchedule(ref _searchText, value); }
    public string ExcludeText { get => _excludeText; set => SetAndSchedule(ref _excludeText, value); }
    public string IdFilterText { get => _idFilterText; set => SetAndSchedule(ref _idFilterText, value); }
    public string ExcludeIdFilterText { get => _excludeIdFilterText; set => SetAndSchedule(ref _excludeIdFilterText, value); }
    public string ProviderFilterText { get => _providerFilterText; set => SetAndSchedule(ref _providerFilterText, value); }
    public int MinOccurrences { get => _minOccurrences; set => SetAndSchedule(ref _minOccurrences, value); }
    public bool HasAnalysisSelection => _analysisSelection is not null;
    public string AnalysisChipText => _analysisSelection?.DisplayName ?? string.Empty;

    internal EventFilter BuildManualFilter()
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

    internal EventQuerySpec BuildQuerySpec()
    {
        var selection = _analysisSelection;
        return new EventQuerySpec(
            BuildManualFilter(),
            MinOccurrences,
            selection is null ? [] : BuildAnalysisClauses(selection),
            selection?.DisplayName ?? string.Empty);
    }

    public void ApplyPreset(string? filterIds)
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
            SetAnalysisSelection(null);
        }
        finally
        {
            _updating = false;
        }
    }

    internal void ApplyAnalysisSelection(AnalysisPresetSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (!_updating)
            SnapshotForUndo();
        SetAnalysisSelection(selection with
        {
            Rules = Array.AsReadOnly(selection.Rules.ToArray())
        });
    }

    internal void ClearAnalysisSelection()
    {
        if (!SetAnalysisSelection(null) || _updating)
            return;

        _refresh();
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
            SetAnalysisSelection(null);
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
            AnalysisSelectionId = _analysisSelection?.Id,
            AnalysisSelection = _analysisSelection,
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
            SetAnalysisSelection(
                snapshot.AnalysisSelection
                ?? (snapshot.AnalysisSelectionId is { } selectionId
                    ? AnalysisProfileCatalog.GetSelection(selectionId)
                    : null));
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

    private static IReadOnlyList<EventMatchClause> BuildAnalysisClauses(
        AnalysisPresetSelection selection)
    {
        return selection.Rules
            .GroupBy(rule => (
                Channel: rule.ChannelName.ToUpperInvariant(),
                Providers: string.Join(
                    '\u001F',
                    rule.ProviderAliases
                        .Order(StringComparer.OrdinalIgnoreCase)
                        .Select(provider => provider.ToUpperInvariant())),
                Terms: string.Join(
                    '\u001F',
                    rule.MessageTerms
                        .Order(StringComparer.OrdinalIgnoreCase)
                        .Select(term => term.ToUpperInvariant()))))
            .Select(group =>
            {
                var logNames = group.Select(rule => rule.ChannelName)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var providers = group.SelectMany(rule => rule.ProviderAliases)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var eventIds = group.SelectMany(rule => rule.EventIds).ToHashSet();
                var terms = group.SelectMany(rule => rule.MessageTerms)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return new EventMatchClause
                {
                    LogNames = logNames.Count == 0 ? null : logNames,
                    Providers = providers.Count == 0 ? null : providers,
                    EventIds = eventIds.Count == 0 ? null : eventIds,
                    MessageTerms = terms.Length == 0 ? null : terms
                };
            })
            .ToArray();
    }

    private bool SetAnalysisSelection(AnalysisPresetSelection? selection)
    {
        if (_analysisSelection == selection)
            return false;

        _analysisSelection = selection;
        OnPropertyChanged(nameof(HasAnalysisSelection));
        OnPropertyChanged(nameof(AnalysisChipText));
        CommandManager.InvalidateRequerySuggested();
        return true;
    }
}
