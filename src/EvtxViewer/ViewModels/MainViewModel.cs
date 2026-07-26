using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using EvtxViewer.Storage;
using EvtxViewer.Core;
using EvtxViewer.Models;
using Microsoft.Win32;

namespace EvtxViewer.ViewModels;

/// <summary>
/// Orquestra carga, filtros, sorting, selecao, export e log de erros.
/// Thread-safe: toda mutacao de ObservableCollection vai para o Dispatcher.
/// </summary>
public sealed class MainViewModel : ViewModelBase, IAsyncDisposable
{
    /// <summary>
    /// Disparado quando uma carga falha por acesso negado (canal protegido, ex: Security).
    /// A View assina e mostra o dialogo de elevacao (UAC). Carrega o label da carga.
    /// </summary>
    public event Action<string>? AdminElevationRequested;

    private readonly EvtxReader _reader = new();
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _queryCts;
    private CancellationTokenSource? _exportCts;
    private Task _activeLoadTask = Task.CompletedTask;
    private Task _activeQueryTask = Task.CompletedTask;
    private Task _activeExportTask = Task.CompletedTask;
    private Task _channelsLoadTask = Task.CompletedTask;
    private readonly object _tasksSync = new();
    private readonly object _operationSync = new();
    private readonly object _disposeSync = new();
    private readonly HashSet<Task> _inFlightTasks = [];
    private Task? _disposeTask;
    private long _loadGeneration;
    private long _queryGeneration;
    private long _exportGeneration;
    private bool _queryInProgress;
    private bool _isExporting;
    private bool _disposed;
    private bool _updatingFilters;
    private readonly DispatcherTimer _searchDebounce = new()
    {
        Interval = TimeSpan.FromMilliseconds(300),
        IsEnabled = false
    };
    /// <summary>Descreve a ultima carga para permitir "Atualizar".</summary>
    private LoadRequest? _lastLoad;

    /// <summary>Cache SQLite persistente. Substitui o buffer em RAM.
    /// Nome do arquivo inclui o MachineGuid da maquina para evitar misturar dados
    /// ao copiar o exe/config para outra maquina (cache sempre comeca vazio la).</summary>
    private readonly EventCache _cache = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "smin_event_viewer", "events-" + ReadMachineGuid() + ".sqlite"));

    /// <summary>Le o MachineGuid do Windows (HKLM\Cryptography). Sem admin.</summary>
    private static string ReadMachineGuid()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string g && !string.IsNullOrWhiteSpace(g))
                return SanitizeFileName(g);
        }
        catch (Exception ex)
        {
            Trace.WriteLine("Falha ao ler MachineGuid: " + ex.Message);
        }
        return "unknown";
    }

    private static string SanitizeFileName(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c);
        return sb.ToString();
    }

    private CacheLoad? _currentCacheLoad;
    private bool _currentLoadComplete;
    private string? _appliedPresetFilterIds;
    private int _bufferedCount;
    private int _matchedCount;
    private bool _hasMoreToLoad;
    private EventPageCursor? _pageCursor;
    private EventSort _sort = new();
    /// <summary>Tamanho do incremento/pagina (~3 telas de 100 linhas cada).</summary>
    private const int PageSize = 300;

    /// <summary>Total de eventos carregados no cache para a carga atual.</summary>
    public int BufferedCount => _bufferedCount;
    /// <summary>True quando ainda ha eventos no cache nao promovidos para a grid.</summary>
    public bool HasMoreToLoad => _hasMoreToLoad;

    private EventRecord? _selectedEvent;
    private string _searchText = string.Empty;
    private string _excludeText = string.Empty;
    private string _idFilterText = string.Empty;
    private string _excludeIdFilterText = string.Empty;
    private string _providerFilterText = string.Empty;
    private int _minOccurrences;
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
        set { if (Set(ref _searchText, value)) ScheduleFilterRefresh(); }
    }
    public string ExcludeText
    {
        get => _excludeText;
        set { if (Set(ref _excludeText, value)) ScheduleFilterRefresh(); }
    }
    public string IdFilterText { get => _idFilterText; set { if (Set(ref _idFilterText, value)) ScheduleFilterRefresh(); } }
    public string ExcludeIdFilterText { get => _excludeIdFilterText; set { if (Set(ref _excludeIdFilterText, value)) ScheduleFilterRefresh(); } }
    public string ProviderFilterText { get => _providerFilterText; set { if (Set(ref _providerFilterText, value)) ScheduleFilterRefresh(); } }
    public int MinOccurrences { get => _minOccurrences; set { if (Set(ref _minOccurrences, value)) ScheduleFilterRefresh(); } }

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
    public ICommand LoadLocalCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ApplyFilterCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand UndoFilterCommand { get; }
    public ICommand FilterByIdCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand ExportJsonCommand { get; }
    public ICommand ExportXmlCommand { get; }
    public ICommand ExportIdsCommand { get; }
    public ICommand CancelLoadCommand { get; }
    public ICommand ShowAboutCommand { get; }
    public ICommand ClearLogCommand { get; }

    public MainViewModel()
    {
        EventsView = CollectionViewSource.GetDefaultView(Events);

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
            new(EventSeverity.Critical,   true,  _ => { _criticalChecked = _; if (ShouldAutoApply()) RefreshFilter(); }),
            new(EventSeverity.Error,      true,  _ => { _errorChecked   = _; if (ShouldAutoApply()) RefreshFilter(); }),
            new(EventSeverity.Warning,    true,  _ => { _warningChecked = _; if (ShouldAutoApply()) RefreshFilter(); }),
            new(EventSeverity.Information,true,  _ => { _infoChecked    = _; if (ShouldAutoApply()) RefreshFilter(); }),
            new(EventSeverity.Verbose,    true,  _ => { _verboseChecked = _; if (ShouldAutoApply()) RefreshFilter(); }),
        ];

        OpenCommand = new RelayCommand(_ => OpenFile());
        OpenChannelCommand = new RelayCommand(OpenChannelNode);
        LoadLocalCommand = new RelayCommand(_ => LoadLocalMachine());
        RefreshCommand = new RelayCommand(_ => ReloadLast(), _ => _lastLoad != null && !IsLoading);
        ApplyFilterCommand = new RelayCommand(_ => RefreshFilter());
        ClearFilterCommand = new RelayCommand(_ => ClearFilter());
        UndoFilterCommand = new RelayCommand(_ => UndoFilter(), _ => _undoSnapshot != null);
        FilterByIdCommand = new RelayCommand(p => FilterById(p));
        ExportCsvCommand = new RelayCommand(_ => Export(".csv"), _ => CanExport());
        ExportJsonCommand = new RelayCommand(_ => Export(".json"), _ => CanExport());
        ExportXmlCommand = new RelayCommand(_ => Export(".xml"), _ => CanExport());
        ExportIdsCommand = new RelayCommand(_ => ExportIds(), _ => CanExport());
        CancelLoadCommand = new RelayCommand(
            _ => CancelCurrentOperation(),
            _ => IsLoading || _isExporting);
        ShowAboutCommand = new RelayCommand(_ => ShowAbout());
        ClearLogCommand = new RelayCommand(_ => LogMessages.Clear());

        BuildLogTree();
        // Pre-carrega os channels de aplicativos/servicos em background (nao trava o startup,
        // elimina o caminho faulted do expandir do no).
        LoadAppServiceLogs();
        // Restaura o ultimo log. Quando nao ha estado salvo, abre System uma unica vez.
        if (!RestoreLastLog())
            LoadLocalMachine();
    }

    /// <summary>Restaura o ultimo log carregado salvo no SQLite (meta:last_load).</summary>
    private bool RestoreLastLog()
    {
        var saved = _cache.GetMeta("last_load");
        if (string.IsNullOrEmpty(saved)) return false;
        var parts = saved.Split('|', 2);
        if (parts.Length != 2) return false;
        if (!Enum.TryParse<LoadKind>(parts[0], out var kind)) return false;
        var source = parts[1];
        if (kind == LoadKind.Channel)
        {
            Log($"Restaurando ultimo log: {source}");
            StartLoad(token => _reader.ReadChannel(source, token), source,
                new LoadRequest { Kind = LoadKind.Channel, Source = source });
            return true;
        }
        if (kind == LoadKind.File && File.Exists(source))
        {
            Log($"Restaurando ultimo arquivo: {source}");
            StartLoad(token => _reader.Read(source, token), Path.GetFileName(source),
                new LoadRequest { Kind = LoadKind.File, Source = source });
            return true;
        }
        return false;
    }

    // ---- Log de erros ----
    public void Log(string msg)
    {
        if (_disposed)
            return;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;
            var stamp = DateTime.Now.ToString("HH:mm:ss");
            LogMessages.Insert(0, $"[{stamp}] {msg}");
            if (LogMessages.Count > 500) LogMessages.RemoveAt(LogMessages.Count - 1);
        });
    }

    private void BuildLogTree()
    {
        LogTree.Clear();
        foreach (var root in LogTreeFactory.Create())
            LogTree.Add(root);
    }

    /// <summary>Carrega canais dinamicos em background (para "Logs de Aplicativos e Servicos").</summary>
    public void LoadAppServiceLogs()
    {
        var appsNode = LogTree.FirstOrDefault(n => n.IsDynamic);
        if (_disposed || appsNode is null || appsNode.Children.Count > 0
            || !_channelsLoadTask.IsCompleted)
            return;

        _channelsLoadTask = TrackTask(LoadAppServiceLogsAsync(appsNode));
    }

    private async Task LoadAppServiceLogsAsync(LogNode appsNode)
    {
        try
        {
            var channels = await Task.Run(_reader.EnumerateChannels).ConfigureAwait(false);
            await InvokeOnUiAsync(() =>
            {
                if (_disposed || appsNode.Children.Count > 0)
                    return;

                var standard = new HashSet<string>
                {
                    "Application", "Security", "Setup", "System", "ForwardedEvents"
                };
                foreach (var channel in channels.Where(channel => !standard.Contains(channel))
                                                .OrderBy(channel => channel, StringComparer.OrdinalIgnoreCase))
                    appsNode.Children.Add(new LogNode(channel, channelName: channel));
                appsNode.IsExpanded = false;
                OnPropertyChanged(nameof(LogTree));
                Log($"Canais carregados: {appsNode.Children.Count} (em 'Logs de Aplicativos e Servicos')");
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await InvokeOnUiAsync(() => Log("ERRO EnumerateChannels: " + ex))
                .ConfigureAwait(false);
        }
    }

    // ---- Carga de eventos (thread-safe via Dispatcher) ----
    private void StartLoad(
        Func<CancellationToken, IEnumerable<EventRecord>> producer,
        string label,
        LoadRequest request,
        bool forceReload = false)
    {
        ThrowIfDisposed();
        ApplyPresetFilter(request.FilterIds);

        var previousTask = _activeLoadTask;
        ++_exportGeneration;
        _isExporting = false;

        var cts = new CancellationTokenSource();
        lock (_operationSync)
        {
            _loadCts?.Cancel();
            _queryCts?.Cancel();
            _exportCts?.Cancel();
            _loadCts = cts;
        }
        var generation = ++_loadGeneration;
        ++_queryGeneration;
        _lastLoad = request;
        _currentCacheLoad = null;
        _currentLoadComplete = false;
        ClearLoadedState();
        IsLoading = true;
        Progress = 0;
        StatusText = $"Carregando: {label}...";
        CommandManager.InvalidateRequerySuggested();

        var loadKey = $"{request.Kind}:{request.Source}";
        var sourceVersion = GetSourceVersion(request);
        _cache.SetMeta("last_load", $"{request.Kind}|{request.Source}");

        // Arquivos sao imutaveis para uma versao de tamanho/data. Canais ao vivo sempre recarregam.
        if (request.Kind == LoadKind.File && !forceReload)
        {
            var cachedLoad = _cache.TryGetCompletedLoad(loadKey, sourceVersion);
            if (cachedLoad is not null)
            {
                lock (_operationSync)
                {
                    if (ReferenceEquals(_loadCts, cts))
                        _loadCts = null;
                    cts.Dispose();
                }
                _currentCacheLoad = cachedLoad;
                _currentLoadComplete = true;
                IsLoading = false;
                Log($"Cache-hit {loadKey}. Sem releitura.");
                RefreshFilter();
                CommandManager.InvalidateRequerySuggested();
                return;
            }
        }

        Log($"Iniciando carga: {label}");
        _activeLoadTask = TrackTask(RunLoadAsync(
            producer, label, loadKey, sourceVersion, generation, cts, previousTask));
    }

    private async Task RunLoadAsync(
        Func<CancellationToken, IEnumerable<EventRecord>> producer,
        string label,
        string loadKey,
        string sourceVersion,
        long generation,
        CancellationTokenSource cts,
        Task previousTask)
    {
        CacheLoad? load = null;
        var token = cts.Token;
        try
        {
            try
            {
                await previousTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Carga anterior terminou com erro: " + ex.Message);
            }

            token.ThrowIfCancellationRequested();
            load = _cache.BeginLoad(loadKey, sourceVersion);
            await InvokeOnUiAsync(() =>
            {
                if (IsCurrentLoad(generation, cts))
                    _currentCacheLoad = load;
            }).ConfigureAwait(false);

            var count = 0;
            var batch = new List<EventRecord>(1000);
            foreach (var record in producer(token))
            {
                token.ThrowIfCancellationRequested();
                batch.Add(record);
                count++;
                if (batch.Count < 1000)
                    continue;

                _cache.InsertBatch(load, batch, token);
                batch.Clear();
                await ReportLoadProgressAsync(generation, cts, count).ConfigureAwait(false);
            }

            if (batch.Count > 0)
                _cache.InsertBatch(load, batch, token);
            token.ThrowIfCancellationRequested();
            _cache.CompleteLoad(load);

            await InvokeOnUiAsync(() =>
            {
                if (!IsCurrentLoad(generation, cts))
                    return;

                _currentCacheLoad = load;
                _currentLoadComplete = true;
                IsLoading = false;
                Progress = count;
                SetBufferedCount(count);
                Log($"Carga OK: {count} eventos no cache.");
                RefreshFilter();
                CommandManager.InvalidateRequerySuggested();
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_operationSync)
                _queryCts?.Cancel();
            if (load is not null)
                TryAbortLoad(load);
            await InvokeOnUiAsync(() =>
            {
                if (!IsCurrentLoad(generation, cts))
                    return;
                _currentCacheLoad = null;
                _currentLoadComplete = false;
                IsLoading = false;
                ClearLoadedState();
                StatusText = "Carga cancelada.";
                Log("Carga cancelada.");
                CommandManager.InvalidateRequerySuggested();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_operationSync)
                _queryCts?.Cancel();
            if (load is not null)
                TryAbortLoad(load);
            await InvokeOnUiAsync(() => HandleLoadFailure(ex, label, generation, cts))
                .ConfigureAwait(false);
        }
        finally
        {
            lock (_operationSync)
            {
                if (ReferenceEquals(_loadCts, cts))
                    _loadCts = null;
                cts.Dispose();
            }
        }
    }

    private async Task ReportLoadProgressAsync(
        long generation,
        CancellationTokenSource cts,
        int count)
    {
        await InvokeOnUiAsync(() =>
        {
            if (!IsCurrentLoad(generation, cts))
                return;

            Progress = count;
            SetBufferedCount(count);
            StatusText = $"Carregando... {count:N0} lidos";
            if (Events.Count == 0 && !_queryInProgress)
                RefreshFilter();
        }).ConfigureAwait(false);
    }

    private void HandleLoadFailure(
        Exception ex,
        string label,
        long generation,
        CancellationTokenSource cts)
    {
        if (!IsCurrentLoad(generation, cts))
            return;

        _currentCacheLoad = null;
        _currentLoadComplete = false;
        IsLoading = false;
        ClearLoadedState();
        if (ex is EvtxReadException evtxError)
        {
            StatusText = "Indisponivel: " + evtxError.Message;
            var accessDenied = evtxError.Message.Contains(
                                   "acesso negado", StringComparison.OrdinalIgnoreCase)
                               || evtxError.Message.Contains(
                                   "access denied", StringComparison.OrdinalIgnoreCase);
            if (accessDenied)
            {
                Log("Carga exige administrador: " + label);
                AdminElevationRequested?.Invoke(label);
            }
            else
            {
                Log("Carga indisponivel: " + evtxError.Message);
            }
        }
        else
        {
            StatusText = "Erro: " + ex.Message;
            Log("ERRO carga: " + ex);
        }
        CommandManager.InvalidateRequerySuggested();
    }

    private void TryAbortLoad(CacheLoad load)
    {
        try { _cache.AbortLoad(load); }
        catch (Exception ex) { Log("ERRO ao descartar carga incompleta: " + ex.Message); }
    }

    /// <summary>Promove a proxima pagina filtrada do cache para a grid.</summary>
    public void PromotePage()
    {
        if (_disposed || _queryInProgress || !_hasMoreToLoad)
            return;
        StartQuery(reset: false);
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
        StartLoad(token => _reader.Read(path, token), Path.GetFileName(path),
            new LoadRequest { Kind = LoadKind.File, Source = path });
    }

    private void OpenChannelNode(object? param)
    {
        if (param is not LogNode node || string.IsNullOrEmpty(node.ChannelName)) return;
        var channel = node.ChannelName!;

        Log($"Lendo channel ao vivo: {channel}" +
            (node.FilterIds != null ? $" (filtro: {node.FilterIds})" : ""));
        if (!string.IsNullOrEmpty(node.Description))
            Log("Desc: " + node.Description);
        StartLoad(token => _reader.ReadChannel(channel, token), channel,
            new LoadRequest { Kind = LoadKind.Channel, Source = channel, FilterIds = node.FilterIds });
    }

    /// <summary>Carrega o log System da maquina local (botao "Maquina local").</summary>
    private void LoadLocalMachine()
    {
        const string channel = "System";
        Log("Carregando maquina local: " + channel);
        StartLoad(token => _reader.ReadChannel(channel, token), channel,
            new LoadRequest { Kind = LoadKind.Channel, Source = channel });
    }

    /// <summary>Recarrega a ultima carga (botao "Atualizar").</summary>
    private void ReloadLast()
    {
        if (_lastLoad is null) return;
        var req = _lastLoad;
        Log("Atualizando: " + req.Source);
        StartLoad(
            token => req.Kind == LoadKind.File
                ? _reader.Read(req.Source, token)
                : _reader.ReadChannel(req.Source, token),
            req.Source, req, forceReload: true);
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
            ExcludeText = _excludeText ?? string.Empty,
            EventIds = EventFilter.ParseIds(_idFilterText),
            ExcludeEventIds = EventFilter.ParseIds(_excludeIdFilterText),
            Severities = sevs.Count == EventLevel.AllSeverities.Count ? null : sevs,
            Providers = providers
        };
    }

    /// <summary>Caixa lateral: EventIDs presentes no resultado filtrado completo.</summary>
    public ObservableCollection<EventIdCount> VisibleEventIds { get; } = [];

    public void RefreshFilter() => StartQuery(reset: true);

    public void ApplySort(string propertyName, ListSortDirection direction)
    {
        var field = propertyName switch
        {
            nameof(EventRecord.RecordId) => EventSortField.RecordId,
            nameof(EventRecord.TimeCreated) => EventSortField.TimeCreated,
            nameof(EventRecord.ProviderName) => EventSortField.ProviderName,
            nameof(EventRecord.EventId) => EventSortField.EventId,
            nameof(EventRecord.LevelDisplayName) => EventSortField.Level,
            nameof(EventRecord.LogName) => EventSortField.LogName,
            nameof(EventRecord.MachineName) => EventSortField.MachineName,
            nameof(EventRecord.Message) => EventSortField.Message,
            _ => EventSortField.CacheOrder
        };
        _sort = new EventSort(field, direction == ListSortDirection.Descending);
        RefreshFilter();
    }

    private void StartQuery(bool reset)
    {
        if (_disposed)
            return;

        var load = _currentCacheLoad;
        if (load is null)
        {
            if (!IsLoading)
                StatusText = "Nenhum evento carregado.";
            return;
        }

        var cts = new CancellationTokenSource();
        lock (_operationSync)
        {
            _queryCts?.Cancel();
            _queryCts = cts;
        }
        var queryGeneration = ++_queryGeneration;
        var loadGeneration = _loadGeneration;
        var filter = BuildFilter();
        var minOccurrences = _minOccurrences;
        var cursor = reset ? null : _pageCursor;
        var sort = _sort;

        if (reset)
        {
            Events.Clear();
            VisibleEventIds.Clear();
            _pageCursor = null;
            SetHasMoreToLoad(false);
        }

        FilterDescription = filter.Description();
        _queryInProgress = true;
        _activeQueryTask = TrackTask(RunQueryAsync(
            load, loadGeneration, queryGeneration, cts,
            filter, minOccurrences, sort, cursor, reset));
    }

    private async Task RunQueryAsync(
        CacheLoad load,
        long loadGeneration,
        long queryGeneration,
        CancellationTokenSource cts,
        EventFilter filter,
        int minOccurrences,
        EventSort sort,
        EventPageCursor? cursor,
        bool reset)
    {
        var token = cts.Token;
        try
        {
            var result = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var (records, nextCursor) = _cache.PageAfter(
                    load, cursor, PageSize, filter, minOccurrences, sort, token);
                if (!reset)
                    return new CacheQueryResult(
                        0, 0, records, nextCursor, null);

                var rawCount = _cache.Count(
                    load, cancellationToken: token);
                var matchedCount = _cache.Count(
                    load, filter, minOccurrences, token);
                var eventIds = _cache.CountEventIds(
                    load, filter, minOccurrences, token);
                token.ThrowIfCancellationRequested();
                return new CacheQueryResult(
                    rawCount, matchedCount, records, nextCursor, eventIds);
            }, token).ConfigureAwait(false);

            await InvokeOnUiAsync(() =>
            {
                if (!IsCurrentQuery(load, loadGeneration, queryGeneration, cts))
                    return;

                if (reset)
                    Events.Clear();
                foreach (var record in result.Records)
                    Events.Add(record);

                _pageCursor = result.Cursor;
                if (result.EventIds is not null)
                {
                    _matchedCount = result.MatchedCount;
                    SetBufferedCount(IsLoading
                        ? Math.Max(_bufferedCount, result.RawCount)
                        : result.RawCount);
                    VisibleEventIds.Clear();
                    foreach (var (eventId, count) in result.EventIds)
                        VisibleEventIds.Add(new EventIdCount(eventId, count));

                    StatusText = IsLoading
                        ? $"Carregando... {_bufferedCount:N0} lidos, {_matchedCount:N0} correspondem"
                        : $"{_matchedCount:N0} de {_bufferedCount:N0} eventos";
                }
                SetHasMoreToLoad(Events.Count < _matchedCount);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Uma consulta mais nova assumiu a UI.
        }
        catch (InvalidOperationException) when (
            !IsCurrentQuery(load, loadGeneration, queryGeneration, cts))
        {
            // A geracao foi substituida enquanto a consulta aguardava o cache.
        }
        catch (Exception ex)
        {
            await InvokeOnUiAsync(() =>
            {
                if (IsCurrentQuery(load, loadGeneration, queryGeneration, cts))
                {
                    StatusText = "Falha ao filtrar: " + ex.Message;
                    Log("ERRO filtro: " + ex);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            await InvokeOnUiAsync(() =>
            {
                lock (_operationSync)
                {
                    if (ReferenceEquals(_queryCts, cts))
                    {
                        _queryInProgress = false;
                        _queryCts = null;
                    }
                }
            }).ConfigureAwait(false);
            lock (_operationSync)
                cts.Dispose();
        }
    }

    private bool ShouldAutoApply() =>
        _autoApplyFilter && !_updatingFilters && !_disposed;

    private void ScheduleFilterRefresh()
    {
        if (!ShouldAutoApply())
            return;
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private bool CanExport() =>
        !_disposed && !_isExporting && _currentLoadComplete && _currentCacheLoad is not null;

    private void CancelCurrentOperation()
    {
        lock (_operationSync)
        {
            if (IsLoading)
                _loadCts?.Cancel();
            else if (_isExporting)
                _exportCts?.Cancel();
        }
    }

    private bool IsCurrentLoad(long generation, CancellationTokenSource cts) =>
        !_disposed
        && generation == _loadGeneration
        && ReferenceEquals(Volatile.Read(ref _loadCts), cts);

    private bool IsCurrentQuery(
        CacheLoad load,
        long loadGeneration,
        long queryGeneration,
        CancellationTokenSource cts) =>
        !_disposed
        && loadGeneration == _loadGeneration
        && queryGeneration == _queryGeneration
        && Equals(load, _currentCacheLoad)
        && ReferenceEquals(Volatile.Read(ref _queryCts), cts);

    private bool IsCurrentExport(long generation, CancellationTokenSource cts) =>
        !_disposed
        && generation == _exportGeneration
        && ReferenceEquals(Volatile.Read(ref _exportCts), cts);

    private static string GetSourceVersion(LoadRequest request)
    {
        if (request.Kind != LoadKind.File)
            return "live";

        var file = new FileInfo(request.Source);
        return $"{file.Length}:{file.LastWriteTimeUtc.Ticks}";
    }

    private void ApplyPresetFilter(string? filterIds)
    {
        _updatingFilters = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(filterIds))
            {
                _idFilterText = filterIds;
                _appliedPresetFilterIds = filterIds;
                OnPropertyChanged(nameof(IdFilterText));
                Log("Filtro personalizado aplicado: " + filterIds);
            }
            else
            {
                if (_appliedPresetFilterIds == _idFilterText)
                {
                    _idFilterText = string.Empty;
                    OnPropertyChanged(nameof(IdFilterText));
                }
                _appliedPresetFilterIds = null;
            }
        }
        finally
        {
            _updatingFilters = false;
        }
    }

    private void SetBufferedCount(int value)
    {
        if (_bufferedCount == value)
            return;
        _bufferedCount = value;
        OnPropertyChanged(nameof(BufferedCount));
    }

    private void SetHasMoreToLoad(bool value)
    {
        if (_hasMoreToLoad == value)
            return;
        _hasMoreToLoad = value;
        OnPropertyChanged(nameof(HasMoreToLoad));
    }

    private void ClearLoadedState()
    {
        _pageCursor = null;
        _matchedCount = 0;
        SetBufferedCount(0);
        SetHasMoreToLoad(false);
        Events.Clear();
        VisibleEventIds.Clear();
        SelectedEvent = null;
    }

    private Task InvokeOnUiAsync(Action action)
    {
        if (_disposed)
            return Task.CompletedTask;

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        return dispatcher.InvokeAsync(action).Task;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void ClearFilter()
    {
        _updatingFilters = true;
        try
        {
            _searchDebounce.IsEnabled = false;
            _searchText = string.Empty; _excludeText = string.Empty;
            _idFilterText = string.Empty; _excludeIdFilterText = string.Empty; _providerFilterText = string.Empty;
            _minOccurrences = 0;
            _appliedPresetFilterIds = null;
            OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(ExcludeText));
            OnPropertyChanged(nameof(IdFilterText)); OnPropertyChanged(nameof(ExcludeIdFilterText)); OnPropertyChanged(nameof(ProviderFilterText));
            OnPropertyChanged(nameof(MinOccurrences));
            foreach (var toggle in SeverityToggles)
                toggle.IsChecked = true;
            _criticalChecked = _errorChecked = _warningChecked = _infoChecked = _verboseChecked = true;
        }
        finally
        {
            _updatingFilters = false;
        }
        _undoSnapshot = null;
        CommandManager.InvalidateRequerySuggested();
        RefreshFilter();
    }

    /// <summary>Snapshot dos filtros para permitir "Desfazer" (ex: apos clicar num ID).</summary>
    private FilterSnapshot? _undoSnapshot;

    /// <summary>Salva estado atual dos filtros para permitir desfazer.</summary>
    private void SnapshotForUndo()
    {
        _undoSnapshot = new FilterSnapshot
        {
            SearchText = _searchText,
            ExcludeText = _excludeText,
            IdFilterText = _idFilterText,
            ExcludeIdFilterText = _excludeIdFilterText,
            ProviderFilterText = _providerFilterText,
            MinOccurrences = _minOccurrences,
            SeverityToggles = SeverityToggles.Select(t => t.IsChecked).ToArray()
        };
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Restaura o estado anterior dos filtros (botao Desfazer).</summary>
    private void UndoFilter()
    {
        if (_undoSnapshot is null) return;
        var s = _undoSnapshot;
        _updatingFilters = true;
        try
        {
            _searchDebounce.IsEnabled = false;
            _searchText = s.SearchText; _excludeText = s.ExcludeText;
            _idFilterText = s.IdFilterText; _excludeIdFilterText = s.ExcludeIdFilterText;
            _providerFilterText = s.ProviderFilterText;
            _minOccurrences = s.MinOccurrences;
            _appliedPresetFilterIds = null;
            OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(ExcludeText));
            OnPropertyChanged(nameof(IdFilterText)); OnPropertyChanged(nameof(ExcludeIdFilterText));
            OnPropertyChanged(nameof(ProviderFilterText)); OnPropertyChanged(nameof(MinOccurrences));
            for (var i = 0; i < SeverityToggles.Count && i < s.SeverityToggles.Length; i++)
                SeverityToggles[i].IsChecked = s.SeverityToggles[i];
        }
        finally
        {
            _updatingFilters = false;
        }
        _undoSnapshot = null;
        CommandManager.InvalidateRequerySuggested();
        RefreshFilter();
    }

    /// <summary>Clica num EventID da caixa lateral: filtra so por ele (snapshot p/ desfazer).</summary>
    private void FilterById(object? param)
    {
        if (param is EventIdCount ec)
        {
            SnapshotForUndo();
            IdFilterText = ec.EventId.ToString();
        }
    }

    private void Export(string ext)
    {
        if (_currentCacheLoad is not { } load)
            return;

        var stamp = DateTime.Now.ToString("yyyyMMddTHHmm", System.Globalization.CultureInfo.InvariantCulture);
        var dlg = new SaveFileDialog
        {
            Filter = ext switch
            {
                ".csv" => "CSV (*.csv)|*.csv",
                ".json" => "JSON (*.json)|*.json",
                ".xml" => "XML (*.xml)|*.xml",
                _ => "Todos (*.*)|*.*"
            },
            FileName = $"eventos_filtrados_{stamp}{ext}"
        };
        if (dlg.ShowDialog() != true) return;

        StartExport(load, BuildFilter(), _minOccurrences, ext, dlg.FileName);
    }

    private void StartExport(
        CacheLoad load,
        EventFilter filter,
        int minOccurrences,
        string extension,
        string destination)
    {
        var cts = new CancellationTokenSource();
        lock (_operationSync)
        {
            _exportCts?.Cancel();
            _exportCts = cts;
        }
        var generation = ++_exportGeneration;
        _isExporting = true;
        StatusText = "Exportando resultado completo...";
        CommandManager.InvalidateRequerySuggested();
        _activeExportTask = TrackTask(RunExportAsync(
            load, filter, minOccurrences, _sort, extension, destination, generation, cts));
    }

    private async Task RunExportAsync(
        CacheLoad load,
        EventFilter filter,
        int minOccurrences,
        EventSort sort,
        string extension,
        string destination,
        long generation,
        CancellationTokenSource cts)
    {
        var token = cts.Token;
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var count = await Task.Run(() =>
            {
                var total = _cache.Count(load, filter, minOccurrences, token);
                var records = _cache.Enumerate(
                    load, filter, minOccurrences, sort, token);
                switch (extension)
                {
                    case ".csv":
                        ExportService.ToCsv(records, temporary);
                        break;
                    case ".json":
                        ExportService.ToJson(records, temporary);
                        break;
                    case ".xml":
                        ExportXml(records, temporary, token);
                        break;
                    default:
                        throw new InvalidOperationException("Formato de exportacao invalido.");
                }
                token.ThrowIfCancellationRequested();
                File.Move(temporary, destination, overwrite: true);
                return total;
            }, token).ConfigureAwait(false);

            await InvokeOnUiAsync(() =>
            {
                if (!IsCurrentExport(generation, cts))
                    return;
                StatusText = $"Exportado {count:N0} eventos.";
                Log($"Export {extension}: {count} eventos -> {Path.GetFileName(destination)}");
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await InvokeOnUiAsync(() =>
            {
                if (IsCurrentExport(generation, cts))
                    StatusText = "Exportacao cancelada.";
            }).ConfigureAwait(false);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            await InvokeOnUiAsync(() =>
            {
                if (IsCurrentExport(generation, cts))
                    StatusText = "Exportacao cancelada.";
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await InvokeOnUiAsync(() =>
            {
                if (!IsCurrentExport(generation, cts))
                    return;
                StatusText = "Falha export: " + ex.Message;
                Log("ERRO export: " + ex);
            }).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteTemporaryFile(temporary);
            await InvokeOnUiAsync(() =>
            {
                lock (_operationSync)
                {
                    if (ReferenceEquals(_exportCts, cts))
                    {
                        if (IsCurrentExport(generation, cts))
                            _isExporting = false;
                        _exportCts = null;
                        CommandManager.InvalidateRequerySuggested();
                    }
                }
            }).ConfigureAwait(false);
            lock (_operationSync)
                cts.Dispose();
        }
    }

    private static void ExportXml(
        IEnumerable<EventRecord> records,
        string path,
        CancellationToken token)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.Write("<Events>");
        foreach (var record in records)
        {
            token.ThrowIfCancellationRequested();
            var body = record.Xml ?? "<Event/>";
            if (body.StartsWith("<Event", StringComparison.OrdinalIgnoreCase))
                writer.Write(body);
            else
                writer.Write("<Event>" + body + "</Event>");
        }
        writer.Write("</Events>");
    }

    /// <summary>Exporta a contagem de EventIDs do resultado filtrado completo.</summary>
    private void ExportIds()
    {
        if (_currentCacheLoad is not { } load)
            return;

        var stamp = DateTime.Now.ToString("yyyyMMddTHHmm", System.Globalization.CultureInfo.InvariantCulture);
        var dlg = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"ids_contagem_{stamp}.csv"
        };
        if (dlg.ShowDialog() != true) return;

        var cts = new CancellationTokenSource();
        lock (_operationSync)
        {
            _exportCts?.Cancel();
            _exportCts = cts;
        }
        var generation = ++_exportGeneration;
        _isExporting = true;
        StatusText = "Exportando contagem de IDs...";
        CommandManager.InvalidateRequerySuggested();
        _activeExportTask = TrackTask(RunExportIdsAsync(
            load, BuildFilter(), _minOccurrences, dlg.FileName, generation, cts));
    }

    private async Task RunExportIdsAsync(
        CacheLoad load,
        EventFilter filter,
        int minOccurrences,
        string destination,
        long generation,
        CancellationTokenSource cts)
    {
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var uniqueCount = await Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
                var counts = _cache.CountEventIds(
                    load, filter, minOccurrences, cts.Token);
                using (var writer = new StreamWriter(temporary, false, new UTF8Encoding(false)))
                {
                    writer.WriteLine("EventId,Quantidade");
                    foreach (var (eventId, count) in counts)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        writer.WriteLine($"{eventId},{count}");
                    }
                }
                cts.Token.ThrowIfCancellationRequested();
                File.Move(temporary, destination, overwrite: true);
                return counts.Count;
            }, cts.Token).ConfigureAwait(false);

            await InvokeOnUiAsync(() =>
            {
                if (!IsCurrentExport(generation, cts))
                    return;
                StatusText = $"IDs exportados: {uniqueCount} unicos.";
                Log($"Export IDs: {uniqueCount} IDs -> {Path.GetFileName(destination)}");
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await InvokeOnUiAsync(() =>
            {
                if (IsCurrentExport(generation, cts))
                    StatusText = "Exportacao cancelada.";
            }).ConfigureAwait(false);
        }
        catch (Exception) when (cts.IsCancellationRequested)
        {
            await InvokeOnUiAsync(() =>
            {
                if (IsCurrentExport(generation, cts))
                    StatusText = "Exportacao cancelada.";
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await InvokeOnUiAsync(() =>
            {
                if (!IsCurrentExport(generation, cts))
                    return;
                StatusText = "Falha export IDs: " + ex.Message;
                Log("ERRO export IDs: " + ex);
            }).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteTemporaryFile(temporary);
            await InvokeOnUiAsync(() =>
            {
                lock (_operationSync)
                {
                    if (ReferenceEquals(_exportCts, cts))
                    {
                        if (IsCurrentExport(generation, cts))
                            _isExporting = false;
                        _exportCts = null;
                        CommandManager.InvalidateRequerySuggested();
                    }
                }
            }).ConfigureAwait(false);
            lock (_operationSync)
                cts.Dispose();
        }
    }

    private static void TryDeleteTemporaryFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            Trace.WriteLine("Falha ao remover arquivo temporario: " + ex.Message);
        }
    }

    private Task TrackTask(Task task)
    {
        lock (_tasksSync)
            _inFlightTasks.Add(task);

        _ = task.ContinueWith(
            completed =>
            {
                lock (_tasksSync)
                    _inFlightTasks.Remove(completed);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return task;
    }

    public ValueTask DisposeAsync() => new(BeginDispose());

    private Task BeginDispose()
    {
        lock (_disposeSync)
        {
            if (_disposeTask is not null)
                return _disposeTask;

            _disposed = true;
            _searchDebounce.Stop();
            AdminElevationRequested = null;

            Task[] tasks;
            lock (_tasksSync)
                tasks = _inFlightTasks.ToArray();
            lock (_operationSync)
            {
                _loadCts?.Cancel();
                _queryCts?.Cancel();
                _exportCts?.Cancel();
            }

            _disposeTask = DisposeResourcesAsync(tasks);
            return _disposeTask;
        }
    }

    private async Task DisposeResourcesAsync(params Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.WriteLine("Falha ao finalizar tarefas: " + ex);
        }
        finally
        {
            lock (_operationSync)
            {
                _loadCts?.Dispose();
                _queryCts?.Dispose();
                _exportCts?.Dispose();
                _loadCts = null;
                _queryCts = null;
                _exportCts = null;
            }
            _cache.Dispose();
        }
    }

    private void ShowAbout()
    {
        var msg = $"smin_event_viewer\nVersao: {AppVersion}   Build: {BuildDate}\nAutor: {Author}\n\n" +
                  "Leitor de arquivos .evtx e logs do Windows.\n" +
                  "Filtros personalizados, export CSV/JSON, leitura ao vivo da maquina local.\n\n" +
                  "https://gitlab.com/mauricio.menon/smin_event_viewer";
        System.Windows.MessageBox.Show(msg, "Sobre", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }

    private sealed record CacheQueryResult(
        int RawCount,
        int MatchedCount,
        IReadOnlyList<EventRecord> Records,
        EventPageCursor? Cursor,
        IReadOnlyList<(int EventId, int Count)>? EventIds);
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
                   bool isDynamic = false, string? customQuery = null,
                   string? filterIds = null, string? description = null)
    {
        Name = name; ChannelName = channelName; IsGroup = isGroup;
        IsDynamic = isDynamic; CustomQuery = customQuery;
        FilterIds = filterIds; Description = description;
    }
    public string Name { get; }
    public string? ChannelName { get; }
    public bool IsGroup { get; }
    public bool IsDynamic { get; }
    public string? CustomQuery { get; }
    /// <summary>Lista de EventIDs separados por virgula para filtros personalizados.</summary>
    public string? FilterIds { get; }
    /// <summary>Descricao humana do que o filtro faz (mostrada na caixa de ajuda).</summary>
    public string? Description { get; }
    /// <summary>Texto de tooltip (mouse-over) do no: descricao + IDs, se houver.</summary>
    public string ToolTipText =>
        string.IsNullOrEmpty(Description)
            ? (IsGroup ? "Grupo de logs" : "Clique para carregar: " + Name)
            : (FilterIds != null ? $"{Description}\nIDs: {FilterIds}" : Description);
    public ObservableCollection<LogNode> Children { get; } = [];
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
}

/// <summary>Descreve uma carga para permitir refresh ("Atualizar").</summary>
public sealed class LoadRequest
{
    public LoadKind Kind { get; init; }
    public string Source { get; init; } = string.Empty;
    public string? FilterIds { get; init; }
}

public enum LoadKind { File, Channel }

/// <summary>Linha da caixa lateral de EventIDs (id + contagem).</summary>
public sealed class EventIdCount(int id, int count) : ViewModelBase
{
    public int EventId { get; } = id;
    public int Count { get; } = count;
    public string Display => $"{EventId,-8} {Count,6}";
    public string ToolTipText => $"EventID {EventId}: {Count} ocorrencias. Clique 2x para filtrar so por este ID.";
}

/// <summary>Snapshot imutavel dos filtros para "Desfazer".</summary>
internal sealed class FilterSnapshot
{
    public string SearchText { get; init; } = string.Empty;
    public string ExcludeText { get; init; } = string.Empty;
    public string IdFilterText { get; init; } = string.Empty;
    public string ExcludeIdFilterText { get; init; } = string.Empty;
    public string ProviderFilterText { get; init; } = string.Empty;
    public int MinOccurrences { get; init; }
    public bool[] SeverityToggles { get; init; } = [];
}
