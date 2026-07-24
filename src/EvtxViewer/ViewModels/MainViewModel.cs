using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using EvtxViewer.Core;
using EvtxViewer.Models;
using Microsoft.Win32;

namespace EvtxViewer.ViewModels;

/// <summary>
/// Orquestra carga, filtros, sorting, selecao, export e log de erros.
/// Thread-safe: toda mutacao de ObservableCollection vai para o Dispatcher.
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
    private readonly TaskScheduler _uiScheduler = TaskScheduler.FromCurrentSynchronizationContext();

    private EventRecord? _selectedEvent;
    private string _searchText = string.Empty;
    private string _idFilterText = string.Empty;
    private string _providerFilterText = string.Empty;
    private string _statusText = "Pronto. Abra um arquivo .evtx ou selecione um log do Windows.";
    private string _filterDescription = "sem filtro";
    private bool _isLoading;
    private int _progress;
    private bool _criticalChecked = true, _errorChecked = true, _warningChecked = true,
                 _infoChecked = true, _verboseChecked = true;
    private bool _autoApplyFilter = true;
    private LogNode? _selectedLog;

    public ObservableCollection<EventRecord> Events { get; } = [];
    public ICollectionView EventsView { get; }
    public ObservableCollection<LogNode> LogTree { get; } = [];
    public ObservableCollection<string> LogMessages { get; } = [];
    public ObservableCollection<SeverityToggle> SeverityToggles { get; }

    public EventRecord? SelectedEvent { get => _selectedEvent; set => Set(ref _selectedEvent, value); }
    public LogNode? SelectedLog { get => _selectedLog; set => Set(ref _selectedLog, value); }

    public string SearchText
    {
        get => _searchText;
        set { if (!Set(ref _searchText, value)) return; if (_autoApplyFilter) _searchDebounce.IsEnabled = true; }
    }
    public string IdFilterText { get => _idFilterText; set { if (Set(ref _idFilterText, value) && _autoApplyFilter) RefreshFilter(); } }
    public string ProviderFilterText { get => _providerFilterText; set { if (Set(ref _providerFilterText, value) && _autoApplyFilter) RefreshFilter(); } }

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string FilterDescription { get => _filterDescription; set => Set(ref _filterDescription, value); }
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
    public int Progress { get => _progress; set => Set(ref _progress, value); }
    public bool AutoApplyFilter { get => _autoApplyFilter; set => Set(ref _autoApplyFilter, value); }

    public string AppVersion { get; }
    public string BuildDate { get; }
    public string Author => "Mauricio Menon";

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

    public ICommand OpenCommand { get; }
    public ICommand OpenChannelCommand { get; }
    public ICommand ApplyFilterCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand ExportJsonCommand { get; }
    public ICommand CancelLoadCommand { get; }
    public ICommand ShowAboutCommand { get; }
    public ICommand ClearLogCommand { get; }

    public MainViewModel()
    {
        EventsView = CollectionViewSource.GetDefaultView(Events);
        EventsView.Filter = FilterPredicate;

        _searchDebounce.Tick += (_, _) => { _searchDebounce.IsEnabled = false; RefreshFilter(); };

        var asm = Assembly.GetExecutingAssembly();
        AppVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                     ?? asm.GetName().Version?.ToString() ?? "0.0.0";
        // AppContext.BaseDirectory funciona em single-file (Assembly.Location e vazio la).
        var exePath = System.IO.Path.Combine(AppContext.BaseDirectory, "smin_event_viewer.exe");
        var probe = File.Exists(exePath) ? exePath : AppContext.BaseDirectory;
        BuildDate = File.GetLastWriteTimeUtc(probe).ToString("yyyy-MM-dd");

        SeverityToggles =
        [
            new(EventSeverity.Critical,   true,  _ => { _criticalChecked = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Error,      true,  _ => { _errorChecked   = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Warning,    true,  _ => { _warningChecked = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Information,true,  _ => { _infoChecked    = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Verbose,    true,  _ => { _verboseChecked = _; if (_autoApplyFilter) RefreshFilter(); }),
        ];

        OpenCommand = new RelayCommand(_ => OpenFile());
        OpenChannelCommand = new RelayCommand(OpenChannelNode);
        ApplyFilterCommand = new RelayCommand(_ => RefreshFilter());
        ClearFilterCommand = new RelayCommand(_ => ClearFilter());
        ExportCsvCommand = new RelayCommand(_ => Export(".csv"), _ => Events.Count > 0);
        ExportJsonCommand = new RelayCommand(_ => Export(".json"), _ => Events.Count > 0);
        CancelLoadCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsLoading);
        ShowAboutCommand = new RelayCommand(_ => ShowAbout());
        ClearLogCommand = new RelayCommand(_ => LogMessages.Clear());

        BuildLogTree();
    }

    // ---- Log de erros ----
    public void Log(string msg)
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var stamp = DateTime.Now.ToString("HH:mm:ss");
            LogMessages.Insert(0, $"[{stamp}] {msg}");
            if (LogMessages.Count > 500) LogMessages.RemoveAt(LogMessages.Count - 1);
        });
    }

    // ---- Arvore de logs (estilo eventvwr) ----
    private void BuildLogTree()
    {
        LogTree.Clear();
        var winLogs = new LogNode("Logs do Windows", isGroup: true);
        foreach (var c in new[] { "Application", "Security", "Setup", "System", "ForwardedEvents" })
            winLogs.Children.Add(new LogNode(c, channelName: c));
        LogTree.Add(winLogs);

        var admin = new LogNode("Eventos Administrativos", isGroup: true);
        admin.Children.Add(new LogNode("Todos os Admin", channelName: null, customQuery: "Admin"));
        LogTree.Add(admin);

        var perm = new LogNode("Mudancas de Permissao", isGroup: true);
        perm.Children.Add(new LogNode("4670,4715,4716...", channelName: null, customQuery: "Perm"));
        LogTree.Add(perm);

        var apps = new LogNode("Logs de Aplicativos e Servicos", isGroup: true, isDynamic: true);
        LogTree.Add(apps);
    }

    /// <summary>Carrega canais dinamicos em background (para "Logs de Aplicativos e Servicos").</summary>
    public void LoadAppServiceLogs()
    {
        var appsNode = LogTree.FirstOrDefault(n => n.IsDynamic);
        if (appsNode == null || appsNode.Children.Count > 0) return;

        Task<IReadOnlyList<string>> LoadTask()
        {
            return Task.Run<IReadOnlyList<string>>(() =>
            {
                try { return _reader.EnumerateChannels(); }
                catch (Exception ex) { Log("Enumerar channels: " + ex.Message); return Array.Empty<string>(); }
            });
        }

        LoadTask().ContinueWith(t =>
        {
            var channels = t.Result;
            if (channels == null) return;
            var padrao = new HashSet<string> { "Application", "Security", "Setup", "System", "ForwardedEvents" };
            foreach (var c in channels.Where(c => !padrao.Contains(c))
                                      .OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
                appsNode.Children.Add(new LogNode(c, channelName: c));
            appsNode.IsExpanded = true;
            OnPropertyChanged(nameof(LogTree));
        }, _uiScheduler);
    }

    // ---- Carga de eventos (thread-safe via Dispatcher) ----
    private void StartLoad(Func<IEnumerable<EventRecord>> producer, string label)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;

        Events.Clear();
        IsLoading = true;
        Progress = 0;
        StatusText = $"Carregando: {label}...";
        Log($"Iniciando carga: {label}");

        Task.Run(() =>
        {
            int count = 0;
            var batch = new List<EventRecord>(512);
            foreach (var rec in producer())
            {
                token.ThrowIfCancellationRequested();
                batch.Add(rec);
                if (batch.Count >= 512)
                {
                    var snap = batch; batch = new(512);
                    dispatcher?.BeginInvoke(() => { foreach (var r in snap) Events.Add(r); });
                    count += snap.Count;
                    Progress = count;
                }
            }
            if (batch.Count > 0)
            {
                var last = batch;
                dispatcher?.BeginInvoke(() => { foreach (var r in last) Events.Add(r); });
                count += last.Count;
            }
            return count;
        }, token).ContinueWith(t =>
        {
            IsLoading = false;
            if (t.IsCanceled) { StatusText = $"Cancelado. {Events.Count:N0} parciais."; Log("Carga cancelada."); return; }
            if (t.IsFaulted)
            {
                var ex = t.Exception?.InnerException ?? t.Exception;
                StatusText = "Erro: " + (ex?.Message ?? "?");
                Log("ERRO carga: " + (ex?.ToString() ?? "?"));
                return;
            }
            StatusText = $"{Events.Count:N0} eventos carregados.";
            Log($"Carga OK: {Events.Count} eventos.");
            RefreshFilter();
        }, _uiScheduler);
    }

    private void OpenFile()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Windows Event Log (*.evtx)|*.evtx|Todos (*.*)|*.*",
            Title = "Selecionar arquivo .evtx"
        };
        if (dlg.ShowDialog() != true) return;
        var path = dlg.FileName;
        Log($"Abrindo arquivo: {path}");
        StartLoad(() => _reader.Read(path, _cts!.Token), Path.GetFileName(path));
    }

    private void OpenChannelNode(object? param)
    {
        if (param is not LogNode node || string.IsNullOrEmpty(node.ChannelName)) return;
        var channel = node.ChannelName!;
        Log($"Lendo channel ao vivo: {channel}");
        StartLoad(() => _reader.ReadChannel(channel, _cts!.Token), channel);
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
            ? "Nenhum evento carregado."
            : $"{matched:N0} de {Events.Count:N0} eventos";
    }

    private void ClearFilter()
    {
        _searchText = string.Empty; _idFilterText = string.Empty; _providerFilterText = string.Empty;
        OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(IdFilterText)); OnPropertyChanged(nameof(ProviderFilterText));
        foreach (var t in SeverityToggles) t.IsChecked = true;
        _criticalChecked = _errorChecked = _warningChecked = _infoChecked = _verboseChecked = true;
        RefreshFilter();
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
            if (ext == ".csv") ExportService.ToCsv(filtered, dlg.FileName);
            else ExportService.ToJson(filtered, dlg.FileName);
            StatusText = $"Exportado {filtered.Count:N0} eventos.";
            Log($"Export {ext}: {filtered.Count} eventos -> {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            StatusText = "Falha export: " + ex.Message;
            Log("ERRO export: " + ex);
        }
    }

    private void ShowAbout()
    {
        var msg = $"smin_event_viewer\nVersao: {AppVersion}  Build: {BuildDate}\nAutor: {Author}\n\n" +
                  $"Leitor de arquivos .evtx e logs do Windows.\n.NET 10 + WPF + wevtapi.dll";
        System.Windows.MessageBox.Show(msg, "Sobre", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }
}

public sealed class SeverityToggle(EventSeverity severity, bool initial, Action<bool> onChange) : ViewModelBase
{
    public EventSeverity Severity { get; } = severity;
    private bool _isChecked = initial;
    public bool IsChecked { get => _isChecked; set { if (Set(ref _isChecked, value)) onChange(value); } }
}

public sealed class ColumnToggle : ViewModelBase
{
    public ColumnToggle(string key, string header, bool initial) { Key = key; Header = header; _isVisible = initial; }
    public string Key { get; }
    public string Header { get; }
    private bool _isVisible;
    public bool IsVisible { get => _isVisible; set => Set(ref _isVisible, value); }
}

/// <summary>No da arvore de logs (grupo ou channel). Nao é um UserControl - puro modelo.</summary>
public sealed class LogNode : ViewModelBase
{
    public LogNode(string name, string? channelName = null, bool isGroup = false,
                   bool isDynamic = false, string? customQuery = null)
    {
        Name = name; ChannelName = channelName; IsGroup = isGroup;
        IsDynamic = isDynamic; CustomQuery = customQuery;
    }
    public string Name { get; }
    public string? ChannelName { get; }
    public bool IsGroup { get; }
    public bool IsDynamic { get; }
    public string? CustomQuery { get; }
    public ObservableCollection<LogNode> Children { get; } = [];
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
}
