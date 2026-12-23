using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Data;
using System.Windows.Input;
using EvtxViewer.Core;
using EvtxViewer.Models;
using EvtxViewer.Services;
using EvtxViewer.Storage;

namespace EvtxViewer.ViewModels;

/// <summary>
/// Orquestra carga, filtros, sorting, selecao, export e log de erros.
/// Thread-safe: toda mutacao de ObservableCollection vai para o Dispatcher.
/// </summary>
public sealed partial class MainViewModel : ViewModelBase, IAsyncDisposable
{
    /// <summary>
    /// Disparado quando uma carga falha por acesso negado (canal protegido, ex: Security).
    /// A View assina e mostra o dialogo de elevacao (UAC). Carrega o label da carga.
    /// </summary>
    public event Action<string>? AdminElevationRequested;

    private readonly EvtxReader _reader;
    private readonly EventCache _cache;
    private readonly EventExportCoordinator _exportCoordinator;
    private readonly IEventDialogs _dialogs;
    private readonly EventLoadService _loadService;
    private readonly EventQueryService _queryService;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _queryCts;
    private Task _activeLoadTask = Task.CompletedTask;
    private Task _channelsLoadTask = Task.CompletedTask;
    private readonly object _tasksSync = new();
    private readonly object _operationSync = new();
    private readonly object _disposeSync = new();
    private readonly HashSet<Task> _inFlightTasks = [];
    private Task? _disposeTask;
    private long _loadGeneration;
    private long _queryGeneration;
    private bool _queryInProgress;
    /// <summary>Fim da ultima consulta da carga atual (Stopwatch); null antes da primeira.</summary>
    private long? _lastQueryEnd;
    private bool _disposed;
    /// <summary>Descreve a ultima carga para permitir "Atualizar".</summary>
    private LoadRequest? _lastLoad;

    private CacheLoad? _currentCacheLoad;
    private bool _currentLoadComplete;
    private int _bufferedCount;
    private int _matchedCount;
    private bool _hasMoreToLoad;
    private EventPageCursor? _pageCursor;
    private EventSort _sort = new();
    /// <summary>Tamanho do incremento/pagina (~3 telas de 100 linhas cada).</summary>
    private const int PageSize = 300;
    private const int MaxLogMessages = 500;
    private const string ClearCacheTitle = "Limpar cache";
    private const string ClearCacheQuestion =
        "Apagar do cache todos os logs ja carregados, menos o que esta na tela?\n\n" +
        "Eles voltam a ser lidos da origem quando forem abertos de novo. " +
        "Outra janela do aplicativo aberta em um desses logs precisa recarregar.";
    private const string UnknownHostDisplay = "Host: nao informado";
    /// <summary>Espera entre o fim de uma consulta sem resultado e a proxima, enquanto a carga cresce.</summary>
    internal static readonly TimeSpan LoadingQueryInterval = TimeSpan.FromSeconds(1);

    /// <summary>Total de eventos carregados no cache para a carga atual.</summary>
    public int BufferedCount => _bufferedCount;
    /// <summary>True quando ainda ha eventos no cache nao promovidos para a grid.</summary>
    public bool HasMoreToLoad => _hasMoreToLoad;

    private EventRecord? _selectedEvent;
    private string _statusText = "Pronto. Abra um arquivo .evtx ou selecione um log do Windows.";
    private string _activeSourceDisplay = "Fonte: nao selecionada";
    private string _activeHostDisplay = UnknownHostDisplay;
    private string _filterDescription = "sem filtro";
    private bool _isLoading;
    private int _progress;
    private bool _autoApplyFilter = true;
    private LogNode? _selectedLog;

    public ObservableCollection<EventRecord> Events { get; } = [];
    public ICollectionView EventsView { get; }
    public ObservableCollection<LogNode> LogTree { get; } = [];
    public ObservableCollection<string> LogMessages { get; } = [];
    public EventFilterViewModel Filters { get; }

    public EventRecord? SelectedEvent
    {
        get => _selectedEvent;
        set
        {
            if (Set(ref _selectedEvent, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }
    public LogNode? SelectedLog { get => _selectedLog; set => Set(ref _selectedLog, value); }

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string ActiveSourceDisplay
    {
        get => _activeSourceDisplay;
        private set
        {
            if (Set(ref _activeSourceDisplay, value))
                OnPropertyChanged(nameof(WindowTitle));
        }
    }
    public string ActiveHostDisplay
    {
        get => _activeHostDisplay;
        private set
        {
            if (Set(ref _activeHostDisplay, value))
                OnPropertyChanged(nameof(WindowTitle));
        }
    }
    public string WindowTitle => $"{AppIdentity.Name} - {ActiveSourceDisplay.Replace("Fonte: ", string.Empty, StringComparison.Ordinal)} - {ActiveHostDisplay.Replace("Host: ", string.Empty, StringComparison.Ordinal)}";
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
    public ICommand FilterByIdCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand ExportJsonCommand { get; }
    public ICommand ExportXmlCommand { get; }
    public ICommand ExportIdsCommand { get; }
    public ICommand CancelLoadCommand { get; }
    public ICommand ShowAboutCommand { get; }
    public ICommand ClearCacheCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand OpenDocumentationCommand { get; }

    public MainViewModel(IEventDialogs dialogs, bool restoreLastLoad)
        : this(new EventCache(EventCacheLocation.GetDefaultPath()), dialogs, restoreLastLoad)
    {
    }

    internal MainViewModel(EventCache cache, IEventDialogs dialogs, bool restoreLastLoad)
    {
        _cache = cache;
        _dialogs = dialogs;
        _reader = new EvtxReader(Log);
        _exportCoordinator = new EventExportCoordinator(
            new CachedEventExporter(_cache),
            new AnalysisSummaryExporter(),
            InvokeOnUiAsync,
            status => StatusText = status,
            Log,
            CommandManager.InvalidateRequerySuggested);
        _loadService = new EventLoadService(_cache, Log);
        _queryService = new EventQueryService(_cache);
        EventsView = CollectionViewSource.GetDefaultView(Events);

        Filters = new EventFilterViewModel(RefreshFilter, ShouldAutoApply);
        InitializeAnalysis();

        var asm = Assembly.GetExecutingAssembly();
        AppVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                     ?? asm.GetName().Version?.ToString() ?? "0.0.0";
        // AppContext.BaseDirectory funciona em single-file (Assembly.Location e vazio la).
        var probe = File.Exists(AppIdentity.AppHostPath)
            ? AppIdentity.AppHostPath
            : AppContext.BaseDirectory;
        BuildDate = File.GetLastWriteTimeUtc(probe).ToString("yyyy-MM-dd");

        OpenCommand = new RelayCommand(_ => OpenFile());
        OpenChannelCommand = new RelayCommand(OpenChannelNode);
        LoadLocalCommand = new RelayCommand(_ => LoadLocalMachine());
        RefreshCommand = new RelayCommand(_ => ReloadLast(), _ => _lastLoad != null && !IsLoading);
        FilterByIdCommand = new RelayCommand(p =>
        {
            if (p is EventIdCount eventId)
                Filters.FilterById(eventId);
        });
        ExportCsvCommand = new RelayCommand(_ => Export(".csv"), _ => CanExport());
        ExportJsonCommand = new RelayCommand(_ => Export(".json"), _ => CanExport());
        ExportXmlCommand = new RelayCommand(_ => Export(".xml"), _ => CanExport());
        ExportIdsCommand = new RelayCommand(_ => ExportIds(), _ => CanExport());
        CancelLoadCommand = new RelayCommand(
            _ => CancelCurrentOperation(),
            _ => IsLoading || _exportCoordinator.IsRunning);
        ShowAboutCommand = new RelayCommand(_ => ShowAbout());
        ClearCacheCommand = new RelayCommand(_ => ClearCache(), _ => !IsLoading);
        ClearLogCommand = new RelayCommand(_ => LogMessages.Clear());
        OpenDocumentationCommand = new RelayCommand(
            _ => OpenMicrosoftDocumentation(),
            _ => SelectedEvent is not null);

        BuildLogTree();
        // Pre-carrega os channels de aplicativos/servicos em background (nao trava o startup,
        // elimina o caminho faulted do expandir do no).
        LoadAppServiceLogs();
        // Restaura o ultimo log. Quando nao ha estado salvo, abre System uma unica vez.
        // Com arquivo inicial a janela nao restaura: a carga seria cancelada em seguida e
        // descartaria no cache a carga ativa que outra janela tem do mesmo log.
        if (restoreLastLoad && !RestoreLastLog())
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
                LoadRequest.ForLocalChannel(source));
            return true;
        }
        if (kind == LoadKind.File && File.Exists(source))
        {
            Log($"Restaurando ultimo arquivo: {source}");
            StartLoad(token => _reader.Read(source, token), Path.GetFileName(source),
                LoadRequest.ForFile(source));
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
            if (LogMessages.Count > MaxLogMessages) LogMessages.RemoveAt(LogMessages.Count - 1);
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
        var appsNode = LogTree.FirstOrDefault(n => n.SystemKey == "application-service-logs");
        if (_disposed || appsNode is null || !_channelsLoadTask.IsCompleted)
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
                if (_disposed)
                    return;

                ReconcileAppServiceLogs(appsNode, channels);
                OnPropertyChanged(nameof(LogTree));
                RefreshAnalysis();
                Log($"Canais carregados: {appsNode.Children.Count} (em 'Logs de Aplicativos e Servicos')");
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await InvokeOnUiAsync(() => Log("ERRO EnumerateChannels: " + ex))
                .ConfigureAwait(false);
        }
    }

    private void ReconcileAppServiceLogs(LogNode appsNode, IEnumerable<string> channels)
    {
        var standard = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Application", "Security", "Setup", "System", "ForwardedEvents"
        };
        var existing = appsNode.Children.Where(node => node.SystemKey is not null)
            .ToDictionary(node => node.SystemKey!, StringComparer.Ordinal);
        var desired = channels.Where(channel => !standard.Contains(channel))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(channel => channel, StringComparer.OrdinalIgnoreCase)
            .Select(channel => existing.GetValueOrDefault(AppServiceKey(channel))
                ?? new LogNode(channel, channelName: channel, systemKey: AppServiceKey(channel)))
            .ToArray();
        var desiredNodes = desired.ToHashSet();

        for (var index = appsNode.Children.Count - 1; index >= 0; index--)
        {
            if (!desiredNodes.Contains(appsNode.Children[index]))
                appsNode.Children.RemoveAt(index);
        }
        for (var index = 0; index < desired.Length; index++)
        {
            var currentIndex = appsNode.Children.IndexOf(desired[index]);
            if (currentIndex < 0)
                appsNode.Children.Insert(index, desired[index]);
            else if (currentIndex != index)
                appsNode.Children.Move(currentIndex, index);
        }

        if (SelectedLog?.SystemKey is { } selectedKey
            && selectedKey.StartsWith("application-service:", StringComparison.Ordinal)
            && !desired.Any(node => node.SystemKey == selectedKey))
            SelectedLog = null;
    }

    private static string AppServiceKey(string channel) =>
        "application-service:" + channel.ToUpperInvariant();

    // ---- Carga de eventos (thread-safe via Dispatcher) ----
    internal void StartLoad(
        Func<CancellationToken, IEnumerable<EventRecord>> producer,
        string label,
        LoadRequest request,
        bool forceReload = false)
    {
        ThrowIfDisposed();
        if (!string.IsNullOrWhiteSpace(request.FilterIds))
            Log("Filtro personalizado aplicado: " + request.FilterIds);
        if (request.AnalysisSelection is { } analysisSelection)
            Filters.ApplyAnalysisSelection(analysisSelection);
        else
            Filters.ApplyPreset(request.FilterIds);

        var previousTask = _activeLoadTask;
        _exportCoordinator.Supersede();
        ResetAnalysis();

        var cts = new CancellationTokenSource();
        lock (_operationSync)
        {
            _loadCts?.Cancel();
            _queryCts?.Cancel();
            _loadCts = cts;
        }
        var generation = ++_loadGeneration;
        ++_queryGeneration;
        _lastQueryEnd = null;
        _lastLoad = request;
        _currentCacheLoad = null;
        _currentLoadComplete = false;
        ActiveSourceDisplay = "Fonte: " + request.SourceDisplay;
        ActiveHostDisplay = request.IsLocalMachine
            ? "Host: " + Environment.MachineName
            : "Host: carregando";
        ClearLoadedState();
        IsLoading = true;
        Progress = 0;
        StatusText = $"Carregando: {label}...";
        CommandManager.InvalidateRequerySuggested();

        var loadKey = request.CacheKey;
        string sourceVersion;
        CacheLoad? cachedLoad = null;
        try
        {
            sourceVersion = GetSourceVersion(request);
            _cache.SetMeta("last_load", $"{request.Kind}|{request.Source}");

            // Arquivos sao imutaveis para uma versao de tamanho/data. Canais ao vivo sempre recarregam.
            if (request.Kind == LoadKind.File && !forceReload)
                cachedLoad = _cache.TryGetCompletedLoad(loadKey, sourceVersion);
        }
        catch (Exception ex)
        {
            // Arquivo apagado ou cache ocupado: a carga termina aqui, sem deixar a tela em "Carregando".
            HandleLoadFailure(ex, label, generation, cts);
            ReleaseLoad(cts);
            return;
        }

        if (cachedLoad is not null)
        {
            ReleaseLoad(cts);
            _currentCacheLoad = cachedLoad;
            _currentLoadComplete = true;
            IsLoading = false;
            UpdateActiveHost(cachedLoad);
            Log($"Cache-hit {loadKey}. Sem releitura.");
            RefreshFilter();
            RefreshCompletedAnalysis();
            CommandManager.InvalidateRequerySuggested();
            return;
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
        var token = cts.Token;
        try
        {
            var result = await _loadService.LoadAsync(
                producer,
                loadKey,
                sourceVersion,
                previousTask,
                load => InvokeOnUiAsync(() =>
                {
                    if (IsCurrentLoad(generation, cts))
                        _currentCacheLoad = load;
                }),
                count => ReportLoadProgressAsync(generation, cts, count),
                token).ConfigureAwait(false);

            await InvokeOnUiAsync(() =>
            {
                if (!IsCurrentLoad(generation, cts))
                    return;

                _currentCacheLoad = result.Load;
                _currentLoadComplete = true;
                UpdateActiveHost(result.Load);
                IsLoading = false;
                Progress = result.Count;
                SetBufferedCount(result.Count);
                Log($"Carga OK: {result.Count} eventos no cache.");
                RefreshFilter();
                RefreshCompletedAnalysis();
                CommandManager.InvalidateRequerySuggested();
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            CancelQueryOf(cts);
            await InvokeOnUiAsync(() =>
            {
                if (!IsCurrentLoad(generation, cts))
                    return;
                ResetUnfinishedLoad();
                StatusText = "Carga cancelada.";
                Log("Carga cancelada.");
                CommandManager.InvalidateRequerySuggested();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            CancelQueryOf(cts);
            await InvokeOnUiAsync(() => HandleLoadFailure(ex, label, generation, cts))
                .ConfigureAwait(false);
        }
        finally
        {
            ReleaseLoad(cts);
        }
    }

    private void ReleaseLoad(CancellationTokenSource loadCts)
    {
        lock (_operationSync)
        {
            if (ReferenceEquals(_loadCts, loadCts))
                _loadCts = null;
            loadCts.Dispose();
        }
    }

    /// <summary>Cancela a consulta so se a carga ainda for a atual; a consulta pode ser de outra fonte.</summary>
    private void CancelQueryOf(CancellationTokenSource loadCts)
    {
        lock (_operationSync)
        {
            if (ReferenceEquals(_loadCts, loadCts))
                _queryCts?.Cancel();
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
            if (Events.Count == 0
                && !_queryInProgress
                && (_lastQueryEnd is not { } end || Stopwatch.GetElapsedTime(end) >= LoadingQueryInterval))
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

        ResetUnfinishedLoad();
        if (ex is EvtxReadException evtxError)
        {
            StatusText = "Indisponivel: " + evtxError.Message;
            if (evtxError.IsAccessDenied)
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

    /// <summary>Estado da tela quando a carga atual e cancelada ou falha.</summary>
    private void ResetUnfinishedLoad()
    {
        _currentCacheLoad = null;
        _currentLoadComplete = false;
        IsLoading = false;
        ClearLoadedState();
        if (_lastLoad?.IsLocalMachine != true)
            ActiveHostDisplay = UnknownHostDisplay;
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
        var path = _dialogs.SelectEvtxFile();
        if (path is null) return;
        OpenEvtxPath(path);
    }

    internal static bool IsEvtxFile(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && File.Exists(path)
        && string.Equals(Path.GetExtension(path), ".evtx", StringComparison.OrdinalIgnoreCase);

    internal void OpenEvtxPath(string path)
    {
        if (!IsEvtxFile(path))
        {
            Log("Arquivo EVTX invalido ou indisponivel: " + path);
            return;
        }

        var request = LoadRequest.ForFile(path);
        Log("Abrindo arquivo: " + request.CanonicalSource);
        StartLoad(token => _reader.Read(request.Source, token), Path.GetFileName(request.Source), request);
    }

    internal void OpenEvtxInNewWindow(string path)
    {
        if (!IsEvtxFile(path))
        {
            Log("Arquivo EVTX invalido ou indisponivel: " + path);
            return;
        }

        try
        {
            var executable = AppIdentity.FindExecutable()
                ?? throw new FileNotFoundException("Executavel do aplicativo nao encontrado.");
            Process.Start(new ProcessStartInfo(executable, '"' + Path.GetFullPath(path) + '"')
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log("ERRO ao abrir nova janela: " + ex);
        }
    }

    private void OpenChannelNode(object? param)
    {
        if (param is not LogNode { Action: LogNodeAction.LoadChannel } node
            || string.IsNullOrEmpty(node.ChannelName))
            return;
        var channel = node.ChannelName!;

        Log($"Lendo channel ao vivo: {channel}" +
            (node.FilterIds != null ? $" (filtro: {node.FilterIds})" : ""));
        if (!string.IsNullOrEmpty(node.Description))
            Log("Desc: " + node.Description);
        StartLoad(token => _reader.ReadChannel(channel, token), channel,
            LoadRequest.ForLocalChannel(channel) with { FilterIds = node.FilterIds });
    }

    internal void ApplyAnalysisSelection(LogNode node)
    {
        if (node.Action != LogNodeAction.ApplyAnalysisSelection || node.Preset is not { } preset)
            return;

        var channels = preset.Rules.Select(rule => rule.ChannelName)
            .Where(channel => !string.IsNullOrWhiteSpace(channel))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (channels.Length != 1)
        {
            Log("Selecao de analise exige um unico channel.");
            return;
        }

        StartLoad(token => _reader.ReadChannel(channels[0], token), channels[0],
            LoadRequest.ForLocalChannel(channels[0]) with { AnalysisSelection = preset });
    }

    /// <summary>Carrega o log System da maquina local (botao "Maquina local").</summary>
    private void LoadLocalMachine()
    {
        const string channel = "System";
        Log("Carregando maquina local: " + channel);
        StartLoad(token => _reader.ReadChannel(channel, token), channel,
            LoadRequest.ForLocalChannel(channel));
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
        var query = Filters.BuildQuerySpec();
        var cursor = reset ? null : _pageCursor;
        var sort = _sort;

        if (reset)
        {
            Events.Clear();
            VisibleEventIds.Clear();
            _pageCursor = null;
            SetHasMoreToLoad(false);
        }

        FilterDescription = query.Description();
        _queryInProgress = true;
        TrackTask(RunQueryAsync(
            load, loadGeneration, queryGeneration, cts,
            query, sort, cursor, reset));
    }

    private async Task RunQueryAsync(
        CacheLoad load,
        long loadGeneration,
        long queryGeneration,
        CancellationTokenSource cts,
        EventQuerySpec query,
        EventSort sort,
        EventPageCursor? cursor,
        bool reset)
    {
        var token = cts.Token;
        try
        {
            var result = await _queryService.QueryAsync(
                load,
                query,
                sort,
                cursor,
                reset,
                PageSize,
                token).ConfigureAwait(false);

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
                RefreshCurrentFilterAnalysis(reset);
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
                        if (loadGeneration == _loadGeneration)
                            _lastQueryEnd = Stopwatch.GetTimestamp();
                    }
                }
            }).ConfigureAwait(false);
            // No encerramento o bloco acima nao roda: sem isto BeginDispose cancelaria um cts ja descartado.
            lock (_operationSync)
            {
                if (ReferenceEquals(_queryCts, cts))
                    _queryCts = null;
                cts.Dispose();
            }
        }
    }

    private bool ShouldAutoApply() => _autoApplyFilter && !_disposed;

    private bool CanExport() =>
        !_disposed
        && !_exportCoordinator.IsRunning
        && _currentLoadComplete
        && _currentCacheLoad is not null;

    private void CancelCurrentOperation()
    {
        lock (_operationSync)
        {
            if (IsLoading)
                _loadCts?.Cancel();
            else
                _exportCoordinator.Cancel();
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

    private static string GetSourceVersion(LoadRequest request)
    {
        if (request.Kind != LoadKind.File)
            return "live";

        var file = new FileInfo(request.Source);
        return $"{file.Length}:{file.LastWriteTimeUtc.Ticks}";
    }

    private void UpdateActiveHost(CacheLoad load)
    {
        if (!Equals(load, _currentCacheLoad))
            return;

        if (_lastLoad?.IsLocalMachine == true)
        {
            ActiveHostDisplay = "Host: " + Environment.MachineName;
            return;
        }

        TrackTask(ReadActiveHostAsync(load));
    }

    /// <summary>Varre a carga fora da thread da UI; o resultado de uma carga substituida e descartado.</summary>
    private async Task ReadActiveHostAsync(CacheLoad load)
    {
        string display;
        string? error = null;
        try
        {
            var hosts = await Task.Run(() => _cache.GetDistinctMachineNames(load)).ConfigureAwait(false);
            display = hosts.Count switch
            {
                0 => UnknownHostDisplay,
                1 => "Host: " + hosts[0],
                _ => "Hosts no arquivo: " + hosts.Count
            };
        }
        catch (Exception ex)
        {
            display = UnknownHostDisplay;
            error = ex.Message;
        }

        await InvokeOnUiAsync(() =>
        {
            if (_disposed || !Equals(load, _currentCacheLoad))
                return;

            ActiveHostDisplay = display;
            if (error is not null)
                Log("ERRO ao identificar host da fonte: " + error);
        }).ConfigureAwait(false);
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

    private void Export(string ext)
    {
        if (_currentCacheLoad is not { } load)
            return;

        var destination = _dialogs.SelectEventExport(ext);
        if (destination is null) return;

        var snapshot = new EventExportSnapshot(
            load,
            Filters.BuildQuerySpec(),
            _sort);
        TrackTask(_exportCoordinator.StartEventsAsync(snapshot, ext, destination));
    }

    /// <summary>Exporta a contagem de EventIDs do resultado filtrado completo.</summary>
    private void ExportIds()
    {
        if (_currentCacheLoad is not { } load)
            return;

        var destination = _dialogs.SelectIdExport();
        if (destination is null) return;

        var snapshot = new EventExportSnapshot(
            load,
            Filters.BuildQuerySpec(),
            _sort);
        TrackTask(_exportCoordinator.StartIdsAsync(snapshot, destination));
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
            DisposeAnalysis();
            Filters.Dispose();
            AdminElevationRequested = null;
            _exportCoordinator.Supersede();

            Task[] tasks;
            lock (_tasksSync)
                tasks = _inFlightTasks.ToArray();
            lock (_operationSync)
            {
                _loadCts?.Cancel();
                _queryCts?.Cancel();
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
                _loadCts = null;
                _queryCts = null;
            }
            _cache.Dispose();
        }
    }

    private void ClearCache()
    {
        if (!_dialogs.Confirm(ClearCacheTitle, ClearCacheQuestion))
            return;

        Log("Limpando o cache...");
        TrackTask(ClearCacheAsync(_currentCacheLoad));
    }

    /// <summary>Apagar centenas de MB leva segundos: roda fora da thread da UI.</summary>
    private async Task ClearCacheAsync(CacheLoad? keep)
    {
        string message;
        try
        {
            var removed = await Task.Run(() => _cache.ClearCompletedLoads(keep)).ConfigureAwait(false);
            message = $"Cache limpo: {removed} log(s) removido(s).";
        }
        catch (Exception ex)
        {
            message = "ERRO ao limpar o cache: " + ex.Message;
        }

        await InvokeOnUiAsync(() => Log(message)).ConfigureAwait(false);
    }

    private void ShowAbout()
    {
        var msg = $"{AppIdentity.Name}\nVersao: {AppVersion}   Build: {BuildDate}\nAutor: {Author}\n\n" +
                  "Leitor de arquivos .evtx e logs do Windows.\n" +
                  AppIdentity.RepositoryUrl;
        _dialogs.ShowAbout(msg);
    }

    private void OpenMicrosoftDocumentation()
    {
        if (SelectedEvent is not { } record)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(MicrosoftDocumentationResolver.GetUrl(record))
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log("ERRO ao abrir documentacao Microsoft: " + ex);
        }
    }

}
