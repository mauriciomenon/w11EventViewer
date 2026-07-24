using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using EvtxViewer.Core;
using EvtxViewer.Models;
using Microsoft.Win32;

namespace EvtxViewer.ViewModels;

/// <summary>
/// Orquestra: carregamento async, filtros, sorting, selecao, export.
/// Nao referencia Views. Expoe Commands e propriedades para binding.
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private readonly EvtxReader _reader = new();
    private CancellationTokenSource? _cts;
    private readonly DispatcherTimer _searchDebounce = new()
    {
        Interval = TimeSpan.FromMilliseconds(300),
        IsEnabled = false
    };
    private EventRecord? _selectedEvent;
    private string _searchText = string.Empty;
    private string _idFilterText = string.Empty;
    private string _providerFilterText = string.Empty;
    private string _statusText = "Nenhum arquivo carregado. Clique em Abrir.";
    private string _filterDescription = "sem filtro";
    private bool _isLoading;
    private int _progress;
    private bool _criticalChecked = true, _errorChecked = true, _warningChecked = true,
                 _infoChecked = true, _verboseChecked = true;
    private bool _autoApplyFilter = true;

    public ObservableCollection<EventRecord> Events { get; } = [];
    public ICollectionView EventsView { get; }

    public ObservableCollection<SeverityToggle> SeverityToggles { get; }

    public EventRecord? SelectedEvent
    {
        get => _selectedEvent;
        set => Set(ref _selectedEvent, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value)) return;
            // Busca textual e cara (percorre XML). Debounce 300ms para nao travar a cada tecla.
            if (_autoApplyFilter) _searchDebounce.IsEnabled = true;
        }
    }
    public string IdFilterText { get => _idFilterText; set { if (Set(ref _idFilterText, value) && _autoApplyFilter) RefreshFilter(); } }
    public string ProviderFilterText { get => _providerFilterText; set { if (Set(ref _providerFilterText, value) && _autoApplyFilter) RefreshFilter(); } }

    /// <summary>Colunas configuraveis. Ligadas a Visibility do DataGrid via converter.</summary>
    public ObservableCollection<ColumnToggle> Columns { get; } =
    [
        new("RecordId", "#", true),
        new("TimeCreated", "Hora", true),
        new("ProviderName", "Source", true),
        new("EventId", "ID", true),
        new("LevelDisplayName", "Level", true),
        new("LogName", "Log", false),
        new("MachineName", "Maquina", false),
        new("Message", "Mensagem", true)
    ];

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string FilterDescription { get => _filterDescription; set => Set(ref _filterDescription, value); }
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
    public int Progress { get => _progress; set => Set(ref _progress, value); }
    public bool AutoApplyFilter { get => _autoApplyFilter; set => Set(ref _autoApplyFilter, value); }

    public ICommand OpenCommand { get; }
    public ICommand LoadChannelCommand { get; }
    public ICommand ApplyFilterCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand ExportJsonCommand { get; }
    public ICommand CancelLoadCommand { get; }

    /// <summary>Channels disponiveis no Windows (carregados sob demanda).</summary>
    public ObservableCollection<string> AvailableChannels { get; } = [];
    private string? _selectedChannel = "System";
    public string? SelectedChannel { get => _selectedChannel; set => Set(ref _selectedChannel, value); }

    public MainViewModel()
    {
        EventsView = CollectionViewSource.GetDefaultView(Events);
        EventsView.Filter = FilterPredicate;

        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.IsEnabled = false;
            RefreshFilter();
        };

        SeverityToggles =
        [
            new(EventSeverity.Critical,   true,  _ => { _criticalChecked = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Error,      true,  _ => { _errorChecked   = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Warning,    true,  _ => { _warningChecked = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Information,true,  _ => { _infoChecked    = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Verbose,    true,  _ => { _verboseChecked = _; if (_autoApplyFilter) RefreshFilter(); }),
        ];

        OpenCommand = new RelayCommand(_ => OpenFile());
        LoadChannelCommand = new RelayCommand(_ => LoadChannel(), _ => !IsLoading && !string.IsNullOrEmpty(_selectedChannel));
        ApplyFilterCommand = new RelayCommand(_ => RefreshFilter());
        ClearFilterCommand = new RelayCommand(_ => ClearFilter());
        ExportCsvCommand = new RelayCommand(_ => Export(".csv"), _ => Events.Count > 0);
        ExportJsonCommand = new RelayCommand(_ => Export(".json"), _ => Events.Count > 0);
        CancelLoadCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsLoading);
    }

    /// <summary>Carrega a lista de channels (lazy, em background).</summary>
    public void RefreshAvailableChannels()
    {
        Task.Run(() => _reader.EnumerateChannels())
            .ContinueWith(t =>
            {
                if (t.IsFaulted) return;
                AvailableChannels.Clear();
                foreach (var c in t.Result.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    AvailableChannels.Add(c);
                // Garante que os comuns estao visiveis no topo.
                var comuns = new[] { "System", "Application", "Security", "Setup" };
                foreach (var c in comuns.Where(c => AvailableChannels.Contains(c)))
                    AvailableChannels.Insert(0, c);
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void LoadChannel()
    {
        if (string.IsNullOrEmpty(_selectedChannel)) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var channel = _selectedChannel;

        Events.Clear();
        IsLoading = true;
        Progress = 0;
        StatusText = $"Lendo channel ao vivo: {channel}...";

        Task.Run(() =>
        {
            int count = 0;
            foreach (var rec in _reader.ReadChannel(channel, token))
            {
                Events.Add(rec);
                if (++count % 500 == 0)
                {
                    Progress = count;
                    StatusText = $"Lendo {channel}... {count:N0} eventos";
                }
            }
            return count;
        }, token).ContinueWith(t =>
        {
            IsLoading = false;
            if (t.IsFaulted)
            {
                StatusText = "Erro: " + (t.Exception?.InnerException?.Message ?? t.Exception?.Message ?? "desconhecido");
                return;
            }
            if (t.IsCanceled)
            {
                StatusText = $"Leitura cancelada. {Events.Count:N0} eventos parciais de {channel}.";
                return;
            }
            RefreshFilter();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private EventFilter BuildFilter()
    {
        var sevs = new HashSet<EventSeverity>();
        if (_criticalChecked) sevs.Add(EventSeverity.Critical);
        if (_errorChecked) sevs.Add(EventSeverity.Error);
        if (_warningChecked) sevs.Add(EventSeverity.Warning);
        if (_infoChecked) sevs.Add(EventSeverity.Information);
        if (_verboseChecked) sevs.Add(EventSeverity.Verbose);

        HashSet<string>? providers = null;
        if (!string.IsNullOrWhiteSpace(_providerFilterText))
            providers = _providerFilterText.Split(',', ';')
                .Select(s => s.Trim()).Where(s => s.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new EventFilter
        {
            SearchText = _searchText ?? string.Empty,
            EventIds = EventFilter.ParseIds(_idFilterText),
            Severities = sevs.Count == EventLevel.AllSeverities.Count ? null : sevs,
            Providers = providers
        };
    }

    private bool FilterPredicate(object item) => item is EventRecord e && BuildFilter().Matches(e);

    public void RefreshFilter()
    {
        EventsView.Refresh();
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        var filter = BuildFilter();
        int matched = Events.Count(filter.Matches);
        FilterDescription = filter.Description();
        StatusText = Events.Count == 0
            ? "Nenhum arquivo carregado."
            : $"{matched:N0} de {Events.Count:N0} eventos";
    }

    private void ClearFilter()
    {
        _searchText = string.Empty;
        _idFilterText = string.Empty;
        _providerFilterText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(IdFilterText));
        OnPropertyChanged(nameof(ProviderFilterText));
        foreach (var t in SeverityToggles) t.IsChecked = true;
        _criticalChecked = _errorChecked = _warningChecked = _infoChecked = _verboseChecked = true;
        RefreshFilter();
    }

    private void OpenFile()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Windows Event Log (*.evtx)|*.evtx|Todos os arquivos (*.*)|*.*",
            Title = "Selecionar arquivo .evtx"
        };
        if (dlg.ShowDialog() != true) return;

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Events.Clear();
        IsLoading = true;
        Progress = 0;
        StatusText = "Carregando...";

        Task.Run(() =>
        {
            int count = 0;
            foreach (var rec in _reader.Read(dlg.FileName, token))
            {
                Events.Add(rec);
                if (++count % 500 == 0)
                {
                    Progress = count;
                    StatusText = $"Carregando... {count:N0} eventos";
                }
            }
            return count;
        }, token).ContinueWith(t =>
        {
            IsLoading = false;
            if (t.IsFaulted)
            {
                StatusText = "Erro: " + (t.Exception?.InnerException?.Message ?? t.Exception?.Message ?? "desconhecido");
                return;
            }
            if (t.IsCanceled)
            {
                StatusText = $"Carregamento cancelado. {Events.Count:N0} eventos parciais.";
                return;
            }
            RefreshFilter();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Export(string ext)
    {
        var dlg = new SaveFileDialog
        {
            Filter = ext == ".csv" ? "CSV (*.csv)|*.csv" : "JSON (*.json)|*.json",
            FileName = "eventos_filtrados" + ext
        };
        if (dlg.ShowDialog() != true) return;

        var filtered = EventsView.OfType<EventRecord>().ToList();
        try
        {
            if (ext == ".csv")
                ExportService.ToCsv(filtered, dlg.FileName);
            else
                ExportService.ToJson(filtered, dlg.FileName);
            StatusText = $"Exportado {filtered.Count:N0} eventos para {Path.GetFileName(dlg.FileName)}.";
        }
        catch (Exception ex)
        {
            StatusText = "Falha ao exportar: " + ex.Message;
        }
    }
}

public sealed class SeverityToggle(EventSeverity severity, bool initial, Action<bool> onChange) : ViewModelBase
{
    public EventSeverity Severity { get; } = severity;
    private bool _isChecked = initial;
    public bool IsChecked
    {
        get => _isChecked;
        set { if (Set(ref _isChecked, value)) onChange(value); }
    }
}

/// <summary>Toggle de coluna: liga/desliga Visibility no DataGrid via converter.</summary>
public sealed class ColumnToggle : ViewModelBase
{
    public ColumnToggle(string key, string header, bool initial)
    {
        Key = key;
        Header = header;
        _isVisible = initial;
    }

    public string Key { get; }
    public string Header { get; }
    private bool _isVisible;
    public bool IsVisible { get => _isVisible; set => Set(ref _isVisible, value); }
}
