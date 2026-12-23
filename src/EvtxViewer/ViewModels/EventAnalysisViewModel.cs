using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using EvtxViewer.Core;
using EvtxViewer.Services;
using EvtxViewer.Storage;

namespace EvtxViewer.ViewModels;

public sealed class EventAnalysisViewModel : ViewModelBase, IDisposable
{
    private const string WindowsFirewallNodeId = "windows-firewall";
    private readonly EventAnalysisService _analysisService;
    private readonly SecurityProductInventoryService _inventoryService;
    private readonly EventFilterViewModel _filters;
    private readonly Func<Action, Task> _invokeOnUiAsync;
    private readonly Action _refreshFilters;
    private readonly Action _requestRefresh;
    private readonly Action<IReadOnlyList<DetectedProtectionNode>> _updateDetectedNodes;
    private readonly Action<string> _log;
    private readonly object _sync = new();
    private CancellationTokenSource? _cancellation;
    private AnalysisRefreshRequest? _pendingRefresh;
    private Task _refreshWorker = Task.CompletedTask;
    private long _generation;
    private AnalysisScope _scope = AnalysisScope.FullLoad;
    private bool _isRefreshing;
    private bool _isInventoryRefreshing;
    private bool _isLocalSource;
    private string _statusText = "Analise indisponivel: carregue um log ou arquivo EVTX.";
    private string _inventoryStatus = string.Empty;
    private EventAnalysisResult? _result;
    private EventQuerySpec? _resultQuery;
    private AnalysisScope? _resultScope;
    private bool _disposed;

    internal EventAnalysisViewModel(
        EventAnalysisService analysisService,
        SecurityProductInventoryService inventoryService,
        EventFilterViewModel filters,
        Func<Action, Task> invokeOnUiAsync,
        Action refreshFilters,
        Action requestRefresh,
        Action<IReadOnlyList<DetectedProtectionNode>> updateDetectedNodes,
        Action<string> log)
    {
        _analysisService = analysisService;
        _inventoryService = inventoryService;
        _filters = filters;
        _invokeOnUiAsync = invokeOnUiAsync;
        _refreshFilters = refreshFilters;
        _requestRefresh = requestRefresh;
        _updateDetectedNodes = updateDetectedNodes;
        _log = log;
        _filters.PropertyChanged += OnFiltersPropertyChanged;

        UseFullLoadCommand = new RelayCommand(_ => SetScope(AnalysisScope.FullLoad));
        UseCurrentFilterCommand = new RelayCommand(_ => SetScope(AnalysisScope.CurrentFilter));
        SelectFamilyCommand = new RelayCommand(item => SelectItem(item as AnalysisItemViewModel));
        SelectProductCommand = new RelayCommand(item => SelectItem(item as AnalysisItemViewModel));
        SelectCategoryCommand = new RelayCommand(item => SelectItem(item as AnalysisItemViewModel));
        RestartFiltersCommand = new RelayCommand(_ => RestartFilters());
        ExportSummaryCommand = new RelayCommand(
            _ => ExportRequested?.Invoke(),
            _ => _result is not null);
    }

    public ObservableCollection<AnalysisItemViewModel> Families { get; } = [];
    public ObservableCollection<AnalysisItemViewModel> Products { get; } = [];
    public ObservableCollection<AnalysisItemViewModel> Categories { get; } = [];
    public ObservableCollection<AnalysisBarViewModel> EventIdBars { get; } = [];
    public ObservableCollection<AnalysisBarViewModel> ProviderBars { get; } = [];
    public ObservableCollection<AnalysisBarViewModel> HourBars { get; } = [];
    public ObservableCollection<DetectedSecurityProductViewModel> LogProtectionProducts { get; } = [];
    public ObservableCollection<DetectedSecurityProductViewModel> LocalInventoryProducts { get; } = [];

    public ICommand UseFullLoadCommand { get; }
    public ICommand UseCurrentFilterCommand { get; }
    public ICommand SelectFamilyCommand { get; }
    public ICommand SelectProductCommand { get; }
    public ICommand SelectCategoryCommand { get; }
    public ICommand RestartFiltersCommand { get; }
    public ICommand ExportSummaryCommand { get; }

    public bool IsFullLoad => _scope == AnalysisScope.FullLoad;
    public bool IsCurrentFilter => _scope == AnalysisScope.CurrentFilter;
    public bool IsRefreshing { get => _isRefreshing; private set => Set(ref _isRefreshing, value); }
    public bool IsInventoryRefreshing { get => _isInventoryRefreshing; private set => Set(ref _isInventoryRefreshing, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string InventoryStatus
    {
        get => _inventoryStatus;
        private set
        {
            if (Set(ref _inventoryStatus, value))
                OnPropertyChanged(nameof(HasInventoryStatus));
        }
    }
    public string FilterLinkText => _filters.HasAnalysisSelection
        ? "Vinculado: " + _filters.AnalysisChipText
        : "Vinculado aos filtros atuais";
    public int TotalCount => _result?.TotalCount ?? 0;
    public int ScopedCount => _result?.ScopedCount ?? 0;
    public string ScopeDisplay => _scope.Describe();
    public string TopEventIdDisplay => _result?.EventIds.FirstOrDefault() is { } item
        ? item.DisplayName + " (" + item.Count.ToString("N0") + ")"
        : "--";
    public string TopProviderDisplay => _result?.Providers.FirstOrDefault() is { } item
        ? item.DisplayName + " (" + item.Count.ToString("N0") + ")"
        : "--";
    public string PeakHourDisplay => _result?.Hours.OrderByDescending(item => item.Count)
        .ThenBy(item => item.DisplayName, StringComparer.Ordinal)
        .FirstOrDefault() is { Count: > 0 } item
        ? item.DisplayName + " (" + item.Count.ToString("N0") + ")"
        : "--";
    public bool HasLogProtectionProducts => LogProtectionProducts.Count > 0;
    public bool HasLocalInventoryProducts => LocalInventoryProducts.Count > 0;
    public bool HasLocalInventorySection => _isLocalSource;
    public bool HasCategories => Categories.Count > 0;
    public bool HasInventoryStatus => !string.IsNullOrWhiteSpace(InventoryStatus);

    internal event Action? ExportRequested;
    internal EventAnalysisResult? Result => _result;
    internal AnalysisExportSnapshot? CreateExportSnapshot() =>
        _result is null || _resultQuery is null || _resultScope is null
            ? null
            : AnalysisExportSnapshot.Create(_resultScope.Value, _resultQuery, _result);

    internal Task RefreshAsync(
        CacheLoad? load,
        EventQuerySpec currentQuery,
        IReadOnlyList<string> registeredChannels,
        bool isLocalSource)
    {
        ArgumentNullException.ThrowIfNull(currentQuery);
        ArgumentNullException.ThrowIfNull(registeredChannels);
        if (_disposed || load is null)
            return Task.CompletedTask;

        Task worker;
        lock (_sync)
        {
            ++_generation;
            Cancel(_cancellation);
            _pendingRefresh = new AnalysisRefreshRequest(
                load,
                currentQuery,
                registeredChannels.ToArray(),
                _scope,
                _generation,
                isLocalSource);
            if (_refreshWorker.IsCompleted)
                _refreshWorker = RunRefreshQueueAsync();
            worker = _refreshWorker;
        }
        IsRefreshing = true;
        IsInventoryRefreshing = false;
        if (_isLocalSource != isLocalSource)
        {
            _isLocalSource = isLocalSource;
            OnPropertyChanged(nameof(HasLocalInventorySection));
        }
        InventoryStatus = string.Empty;
        Replace(LocalInventoryProducts, []);
        StatusText = "Atualizando analise...";
        return worker;
    }

    internal void Supersede()
    {
        CancellationTokenSource? cancellation;
        lock (_sync)
        {
            ++_generation;
            cancellation = _cancellation;
            _cancellation = null;
            _pendingRefresh = null;
        }
        Cancel(cancellation);
    }

    internal void Clear()
    {
        Supersede();
        _result = null;
        _resultQuery = null;
        _resultScope = null;
        IsRefreshing = false;
        IsInventoryRefreshing = false;
        if (_isLocalSource)
        {
            _isLocalSource = false;
            OnPropertyChanged(nameof(HasLocalInventorySection));
        }
        StatusText = "Analise indisponivel: carregue um log ou arquivo EVTX.";
        InventoryStatus = string.Empty;
        Replace(Families, []);
        Replace(Products, []);
        Replace(Categories, []);
        Replace(EventIdBars, []);
        Replace(ProviderBars, []);
        Replace(HourBars, []);
        Replace(LogProtectionProducts, []);
        Replace(LocalInventoryProducts, []);
        _updateDetectedNodes([]);
        NotifyResultChanged();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _filters.PropertyChanged -= OnFiltersPropertyChanged;
        Supersede();
        ExportRequested = null;
    }

    private async Task RunRefreshQueueAsync()
    {
        while (true)
        {
            AnalysisRefreshRequest? request;
            CancellationTokenSource cancellation;
            lock (_sync)
            {
                request = _pendingRefresh;
                _pendingRefresh = null;
                if (request is null)
                {
                    // Libera a vaga ainda dentro do lock: a tarefa so vira IsCompleted depois,
                    // e um pedido nesse intervalo ficaria na fila sem ninguem para atender.
                    _refreshWorker = Task.CompletedTask;
                    return;
                }
                cancellation = new CancellationTokenSource();
                _cancellation = cancellation;
            }
            await RefreshCoreAsync(request, cancellation).ConfigureAwait(false);
        }
    }

    private async Task RefreshCoreAsync(
        AnalysisRefreshRequest request,
        CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            var result = await _analysisService.AnalyzeAsync(
                request.Load,
                request.Query,
                request.Scope,
                token).ConfigureAwait(false);
            var products = BuildLogProtectionProducts(result);
            var nodes = BuildDetectedNodes(products, request.RegisteredChannels);

            await _invokeOnUiAsync(() =>
            {
                if (!IsCurrent(request.Generation, cancellation))
                    return;

                _result = result;
                _resultQuery = request.Query;
                _resultScope = request.Scope;
                Replace(Families, ToItems(result.Families, SelectFamilyCommand));
                Replace(Products, ToItems(result.Products, SelectProductCommand));
                Replace(Categories, ToItems(result.Categories, SelectCategoryCommand));
                Replace(EventIdBars, ToBars(result.EventIds));
                Replace(ProviderBars, ToBars(result.Providers));
                Replace(HourBars, ToBars(result.Hours));
                Replace(LogProtectionProducts, products);
                _updateDetectedNodes(nodes);
                if (!request.IsLocalSource)
                {
                    Replace(LocalInventoryProducts, []);
                    InventoryStatus = string.Empty;
                }
                StatusText = result.ScopedCount == 0
                    ? "Nenhum evento encontrado no escopo atual."
                    : $"{result.ScopedCount:N0} eventos no escopo {request.Scope.Describe().ToLowerInvariant()}.";
                IsRefreshing = false;
                NotifyResultChanged();
            }).ConfigureAwait(false);

            if (request.IsLocalSource && IsGenerationCurrent(request.Generation))
                _ = RefreshLocalInventoryAsync(request.Generation);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await PublishCancellationAsync(request.Generation, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log("ERRO analise: " + ex);
            await _invokeOnUiAsync(() =>
            {
                if (!IsCurrent(request.Generation, cancellation))
                    return;

                IsRefreshing = false;
                StatusText = "Falha ao atualizar analise: " + ex.Message;
            }).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                if (IsCurrent(request.Generation, cancellation))
                    _cancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private async Task RefreshLocalInventoryAsync(long generation)
    {
        try
        {
            await _invokeOnUiAsync(() =>
            {
                if (IsGenerationCurrent(generation))
                    IsInventoryRefreshing = true;
            }).ConfigureAwait(false);
            var inventory = await ReadInventoryAsync(
                _inventoryService.QueryAsync(CancellationToken.None),
                CancellationToken.None).ConfigureAwait(false);
            await _invokeOnUiAsync(() =>
            {
                if (!IsGenerationCurrent(generation))
                    return;

                Replace(LocalInventoryProducts, inventory.Products
                    .Where(product => !string.IsNullOrWhiteSpace(product.Name))
                    .GroupBy(product => product.ProfileId ?? product.Kind + ":" + product.Name,
                        StringComparer.OrdinalIgnoreCase)
                    .Select(group => new DetectedSecurityProductViewModel(group.First()))
                    .OrderBy(product => product.Kind)
                    .ThenBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray());
                InventoryStatus = GetInventoryStatus(inventory);
                IsInventoryRefreshing = false;
                OnPropertyChanged(nameof(HasLocalInventoryProducts));
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log("ERRO inventario de seguranca: " + ex);
            await _invokeOnUiAsync(() =>
            {
                if (!IsGenerationCurrent(generation))
                    return;
                InventoryStatus = "Inventario de seguranca indisponivel.";
                IsInventoryRefreshing = false;
            }).ConfigureAwait(false);
        }
    }

    private async Task<SecurityProductInventoryResult> ReadInventoryAsync(
        Task<SecurityProductInventoryResult> inventoryTask,
        CancellationToken cancellationToken)
    {
        try
        {
            return await inventoryTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log("ERRO inventario de seguranca: " + ex);
            return new SecurityProductInventoryResult(
                Array.Empty<SecurityProductInfo>(),
                SecurityProductInventoryAvailability.Unavailable,
                "Inventario de seguranca indisponivel.");
        }
    }

    private async Task PublishCancellationAsync(long generation, CancellationTokenSource cancellation)
    {
        await _invokeOnUiAsync(() =>
        {
            if (IsCurrent(generation, cancellation))
                IsRefreshing = false;
        }).ConfigureAwait(false);
    }

    private void SetScope(AnalysisScope scope)
    {
        if (_scope == scope || _disposed)
            return;

        _scope = scope;
        OnPropertyChanged(nameof(IsFullLoad));
        OnPropertyChanged(nameof(IsCurrentFilter));
        OnPropertyChanged(nameof(ScopeDisplay));
        _requestRefresh();
    }

    private void SelectItem(AnalysisItemViewModel? item)
    {
        if (_disposed || item?.Selection is not { } selection)
            return;

        _filters.ApplyAnalysisSelection(selection);
        _refreshFilters();
        RequestFullLoadRefresh();
    }

    private void RestartFilters()
    {
        if (_disposed)
            return;

        _filters.ClearCommand.Execute(null);
        RequestFullLoadRefresh();
    }

    // No escopo do filtro, a consulta da grade ja repete a analise ao terminar;
    // na carga completa so este pedido leva a selecao nova para o resumo exportado.
    private void RequestFullLoadRefresh()
    {
        if (IsFullLoad)
            _requestRefresh();
    }

    private static IReadOnlyList<DetectedSecurityProductViewModel> BuildLogProtectionProducts(
        EventAnalysisResult result)
    {
        var products = new List<DetectedSecurityProductViewModel>();
        foreach (var product in result.Products)
        {
            var profile = AnalysisProfileCatalog.Products.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, product.Id, StringComparison.Ordinal));
            if (profile is null)
                continue;
            products.Add(new DetectedSecurityProductViewModel(
                profile.Id,
                profile.DisplayName,
                "Antivirus",
                product.Count,
                product.Selection,
                result.ProductChannels.GetValueOrDefault(profile.Id, Array.Empty<string>()),
                result.ProductProviders.GetValueOrDefault(profile.Id, Array.Empty<string>())));
        }
        var firewall = result.Families.FirstOrDefault(item => item.Id == AnalysisProfileCatalog.FirewallFamilyId);
        if (firewall is not null)
        {
            products.Add(new DetectedSecurityProductViewModel(
                WindowsFirewallNodeId,
                "Firewall Windows",
                "Firewall",
                firewall.Count,
                firewall.Selection,
                result.FamilyChannels.GetValueOrDefault(AnalysisProfileCatalog.FirewallFamilyId, Array.Empty<string>()),
                Array.Empty<string>()));
        }
        return products
            .OrderBy(product => product.Kind)
            .ThenBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<DetectedProtectionNode> BuildDetectedNodes(
        IReadOnlyList<DetectedSecurityProductViewModel> products,
        IReadOnlyList<string> registeredChannels)
    {
        var result = new List<DetectedProtectionNode>(products.Count);
        foreach (var product in products)
        {
            var selection = BuildChannelSelection(
                product.Selection,
                product.EvidenceChannels,
                registeredChannels);
            selection ??= BuildProviderFallbackSelection(product, registeredChannels);
            var description = product.HasEvents
                ? selection is not null
                    ? $"Produto detectado. {product.EventCount:N0} eventos no escopo; clique para carregar o canal e aplicar o filtro."
                    : $"Produto detectado. {product.EventCount:N0} eventos no escopo, sem canal registrado para refinamento."
                : "Produto encontrado no log atual.";
            result.Add(new DetectedProtectionNode(product.Id, product.Name, description, selection));
        }
        return result;
    }

    private static AnalysisPresetSelection? BuildChannelSelection(
        AnalysisPresetSelection? selection,
        IReadOnlyList<string> evidenceChannels,
        IReadOnlyList<string> registeredChannels)
    {
        if (selection is null)
            return null;

        var channels = registeredChannels.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var evidence = evidenceChannels
            .Where(channels.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(ChannelOrder)
            .ToArray();
        if (evidence.Length == 0)
            return null;
        var exactChannel = selection.Rules
            .Select(rule => rule.ChannelName)
            .Where(channel => !string.IsNullOrWhiteSpace(channel)
                && evidence.Contains(channel, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(ChannelOrder)
            .FirstOrDefault();
        if (exactChannel is not null)
        {
            return new AnalysisPresetSelection(
                selection.Id,
                selection.DisplayName,
                Array.AsReadOnly(selection.Rules.Where(rule => string.Equals(
                    rule.ChannelName,
                    exactChannel,
                    StringComparison.OrdinalIgnoreCase)).ToArray()));
        }

        var fallback = evidence.FirstOrDefault();
        if (fallback is null || selection.Rules.Any(rule => !string.IsNullOrWhiteSpace(rule.ChannelName)))
            return null;

        return new AnalysisPresetSelection(
            selection.Id,
            selection.DisplayName,
            Array.AsReadOnly(selection.Rules.Select(rule => rule with { ChannelName = fallback }).ToArray()));
    }

    private static AnalysisPresetSelection? BuildProviderFallbackSelection(
        DetectedSecurityProductViewModel product,
        IReadOnlyList<string> registeredChannels)
    {
        if (!product.HasEvents || product.Selection is not null || product.EvidenceProviders.Count == 0)
            return null;

        var channel = product.EvidenceChannels
            .Where(candidate => registeredChannels.Contains(
                candidate,
                StringComparer.OrdinalIgnoreCase))
            .OrderBy(ChannelOrder)
            .FirstOrDefault();
        var profile = AnalysisProfileCatalog.Products.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, product.Id, StringComparison.Ordinal));
        if (channel is null || profile is null)
            return null;

        var rule = new AnalysisEventRule(
            "detected-" + profile.Id,
            AnalysisProfileCatalog.AntivirusFamilyId,
            AnalysisProfileCatalog.GeneralCategoryId,
            AnalysisProfileCatalog.GeneralCategoryName,
            product.Name,
            profile.Id,
            channel,
            Array.AsReadOnly(product.EvidenceProviders.ToArray()),
            new HashSet<int>(),
            Array.Empty<string>(),
            AnalysisConfidence.Uncatalogued,
            false,
            "Filtro por provider e canal com evidencia observada.");
        return new AnalysisPresetSelection(
            rule.Id,
            product.Name,
            Array.AsReadOnly([rule]));
    }

    private static int ChannelOrder(string channel) => channel switch
    {
        "Microsoft-Windows-Windows Defender/Operational" => 0,
        "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall" => 0,
        "Application" => 1,
        "System" => 2,
        "Security" => 3,
        _ => 4
    };

    private static IReadOnlyList<AnalysisItemViewModel> ToItems(
        IReadOnlyList<AnalysisCount> counts,
        ICommand command) => counts.Select(count => new AnalysisItemViewModel(
            count.Id,
            count.DisplayName,
            count.Count,
            count.Selection,
            command)).ToArray();

    private static IReadOnlyList<AnalysisBarViewModel> ToBars(IReadOnlyList<AnalysisCount> counts)
    {
        var maximum = counts.Count == 0 ? 0 : counts.Max(item => item.Count);
        return counts.Select(item => new AnalysisBarViewModel(
            item.DisplayName,
            item.Count,
            maximum == 0 ? 0 : item.Count * 100d / maximum)).ToArray();
    }

    private static string GetInventoryStatus(SecurityProductInventoryResult inventory) =>
        inventory.Availability switch
        {
            SecurityProductInventoryAvailability.Available when inventory.Products.Count == 0 =>
                "Nenhum produto de seguranca detectado.",
            SecurityProductInventoryAvailability.Available => string.Empty,
            _ => inventory.AvailabilityMessage ?? "Inventario de seguranca indisponivel."
        };

    private bool IsCurrent(long generation, CancellationTokenSource cancellation) =>
        !_disposed
        && generation == _generation
        && ReferenceEquals(_cancellation, cancellation);

    private bool IsGenerationCurrent(long generation) =>
        !_disposed && generation == Volatile.Read(ref _generation);

    private static void Replace<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        target.Clear();
        foreach (var item in source)
            target.Add(item);
    }

    private static void Cancel(CancellationTokenSource? cancellation)
    {
        if (cancellation is null)
            return;

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // A consulta terminou entre a troca de geracao e o cancelamento.
        }
    }

    private void OnFiltersPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EventFilterViewModel.HasAnalysisSelection)
            or nameof(EventFilterViewModel.AnalysisChipText))
        {
            OnPropertyChanged(nameof(FilterLinkText));
        }
    }

    private void NotifyResultChanged()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ScopedCount));
        OnPropertyChanged(nameof(TopEventIdDisplay));
        OnPropertyChanged(nameof(TopProviderDisplay));
        OnPropertyChanged(nameof(PeakHourDisplay));
        OnPropertyChanged(nameof(HasLogProtectionProducts));
        OnPropertyChanged(nameof(HasLocalInventoryProducts));
        OnPropertyChanged(nameof(HasCategories));
        CommandManager.InvalidateRequerySuggested();
    }

    private sealed record AnalysisRefreshRequest(
        CacheLoad Load,
        EventQuerySpec Query,
        IReadOnlyList<string> RegisteredChannels,
        AnalysisScope Scope,
        long Generation,
        bool IsLocalSource);
}
