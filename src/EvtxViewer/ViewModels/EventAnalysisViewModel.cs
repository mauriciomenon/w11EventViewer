using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using EvtxViewer.Core;
using EvtxViewer.Services;
using EvtxViewer.Storage;

namespace EvtxViewer.ViewModels;

public sealed class EventAnalysisViewModel : ViewModelBase, IDisposable
{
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
    private long _generation;
    private AnalysisScope _scope = AnalysisScope.FullLoad;
    private bool _isRefreshing;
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
    public ObservableCollection<DetectedSecurityProductViewModel> DetectedProducts { get; } = [];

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
    public string ScopeDisplay => IsFullLoad ? "Carga completa" : "Filtro atual";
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
    public bool HasDetectedProducts => DetectedProducts.Count > 0;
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
        IReadOnlyList<string> registeredChannels)
    {
        ArgumentNullException.ThrowIfNull(currentQuery);
        ArgumentNullException.ThrowIfNull(registeredChannels);
        Supersede();
        if (_disposed || load is null)
            return Task.CompletedTask;

        var cancellation = new CancellationTokenSource();
        var scope = _scope;
        long generation;
        lock (_sync)
        {
            generation = ++_generation;
            _cancellation = cancellation;
        }
        IsRefreshing = true;
        StatusText = "Atualizando analise...";
        return RefreshCoreAsync(
            load,
            currentQuery,
            registeredChannels.ToArray(),
            scope,
            generation,
            cancellation);
    }

    internal void Supersede()
    {
        CancellationTokenSource? cancellation;
        lock (_sync)
        {
            ++_generation;
            cancellation = _cancellation;
            _cancellation = null;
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
        StatusText = "Analise indisponivel: carregue um log ou arquivo EVTX.";
        InventoryStatus = string.Empty;
        Replace(Families, []);
        Replace(Products, []);
        Replace(Categories, []);
        Replace(EventIdBars, []);
        Replace(ProviderBars, []);
        Replace(HourBars, []);
        Replace(DetectedProducts, []);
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

    private async Task RefreshCoreAsync(
        CacheLoad load,
        EventQuerySpec query,
        IReadOnlyList<string> registeredChannels,
        AnalysisScope scope,
        long generation,
        CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            var analysisTask = _analysisService.AnalyzeAsync(load, query, scope, token);
            var inventoryTask = ReadInventoryAsync(_inventoryService.QueryAsync(token), token);
            await Task.WhenAll(analysisTask, inventoryTask).ConfigureAwait(false);
            var result = await analysisTask.ConfigureAwait(false);
            var inventory = await inventoryTask.ConfigureAwait(false);
            var products = BuildDetectedProducts(inventory, result);
            var nodes = BuildDetectedNodes(products, registeredChannels);

            await _invokeOnUiAsync(() =>
            {
                if (!IsCurrent(generation, cancellation))
                    return;

                _result = result;
                _resultQuery = query;
                _resultScope = scope;
                Replace(Families, ToItems(result.Families, SelectFamilyCommand));
                Replace(Products, ToItems(result.Products, SelectProductCommand));
                Replace(Categories, ToItems(result.Categories, SelectCategoryCommand));
                Replace(EventIdBars, ToBars(result.EventIds));
                Replace(ProviderBars, ToBars(result.Providers));
                Replace(HourBars, ToBars(result.Hours));
                Replace(DetectedProducts, products);
                _updateDetectedNodes(nodes);
                InventoryStatus = GetInventoryStatus(inventory);
                StatusText = result.ScopedCount == 0
                    ? "Nenhum evento encontrado no escopo atual."
                    : $"{result.ScopedCount:N0} eventos no escopo {GetScopeDisplay(scope).ToLowerInvariant()}.";
                IsRefreshing = false;
                NotifyResultChanged();
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await PublishCancellationAsync(generation, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log("ERRO analise: " + ex);
            await _invokeOnUiAsync(() =>
            {
                if (!IsCurrent(generation, cancellation))
                    return;

                IsRefreshing = false;
                StatusText = "Falha ao atualizar analise: " + ex.Message;
            }).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                if (IsCurrent(generation, cancellation))
                    _cancellation = null;
            }
            cancellation.Dispose();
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
        _requestRefresh();
    }

    private void RestartFilters()
    {
        if (_disposed)
            return;

        _filters.ClearCommand.Execute(null);
        _requestRefresh();
    }

    private IReadOnlyList<DetectedSecurityProductViewModel> BuildDetectedProducts(
        SecurityProductInventoryResult inventory,
        EventAnalysisResult result)
    {
        var byProduct = result.Products.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var firewall = result.Families.FirstOrDefault(item => item.Id == "firewall");
        return inventory.Products
            .Where(product => !string.IsNullOrWhiteSpace(product.Name))
            .GroupBy(
                product => product.ProfileId ?? product.Kind + ":" + product.Name,
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(product => product.Kind)
            .ThenBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
            .Select(product =>
            {
                var match = product.ProfileId is { } profileId
                    ? byProduct.GetValueOrDefault(profileId)
                    : product.Kind == SecurityProductKind.Firewall ? firewall : null;
                var channels = product.ProfileId is { } id
                    ? result.ProductChannels.GetValueOrDefault(id, Array.Empty<string>())
                    : product.Kind == SecurityProductKind.Firewall
                        ? result.FamilyChannels.GetValueOrDefault("firewall", Array.Empty<string>())
                        : Array.Empty<string>();
                var providers = product.ProfileId is { } providerId
                    ? result.ProductProviders.GetValueOrDefault(providerId, Array.Empty<string>())
                    : Array.Empty<string>();
                return new DetectedSecurityProductViewModel(
                    product,
                    match?.Count ?? 0,
                    match?.Selection,
                    channels,
                    providers);
            })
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
                : "Produto detectado pelo Windows Security Center. Sem eventos nesta carga.";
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
            "antivirus",
            "general",
            "Eventos gerais",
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

    private static string GetScopeDisplay(AnalysisScope scope) =>
        scope == AnalysisScope.FullLoad ? "Carga completa" : "Filtro atual";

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
        OnPropertyChanged(nameof(HasDetectedProducts));
        OnPropertyChanged(nameof(HasCategories));
        CommandManager.InvalidateRequerySuggested();
    }
}
