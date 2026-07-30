using EvtxViewer.Core;
using EvtxViewer.Services;

namespace EvtxViewer.ViewModels;

public sealed partial class MainViewModel
{
    public EventAnalysisViewModel Analysis { get; private set; } = null!;

    private void InitializeAnalysis()
    {
        Analysis = new EventAnalysisViewModel(
            new EventAnalysisService(_cache),
            new SecurityProductInventoryService(Log),
            Filters,
            InvokeOnUiAsync,
            RefreshFilter,
            RefreshAnalysis,
            ReconcileDetectedProtectionNodes,
            Log);
        Analysis.ExportRequested += ExportAnalysisSummary;
    }

    private void ResetAnalysis()
    {
        Analysis.Supersede();
        Analysis.Clear();
    }

    private void RefreshCompletedAnalysis()
    {
        if (Analysis.IsFullLoad)
            RefreshAnalysis();
    }

    private void RefreshCurrentFilterAnalysis(bool reset)
    {
        if (reset && Analysis.IsCurrentFilter)
            RefreshAnalysis();
    }

    private void RefreshAnalysis()
    {
        if (_disposed || !_currentLoadComplete || _currentCacheLoad is not { } load)
            return;

        TrackTask(Analysis.RefreshAsync(
            load,
            Filters.BuildQuerySpec(),
            GetRegisteredChannels(),
            _lastLoad?.IsLocalMachine == true));
    }

    private IReadOnlyList<string> GetRegisteredChannels()
    {
        var channels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in LogTree)
            AddChannels(root, channels);
        if (_lastLoad is { Kind: LoadKind.Channel, Source: { Length: > 0 } source })
            channels.Add(source);
        return channels.OrderBy(channel => channel, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void AddChannels(LogNode node, ISet<string> channels)
    {
        if (!string.IsNullOrWhiteSpace(node.ChannelName))
            channels.Add(node.ChannelName);
        foreach (var child in node.Children)
            AddChannels(child, channels);
    }

    private void ReconcileDetectedProtectionNodes(IReadOnlyList<DetectedProtectionNode> nodes)
    {
        var group = LogTree.FirstOrDefault(node => node.SystemKey == "detected-protection");
        if (group is null)
            return;

        var existing = group.Children
            .Where(node => node.SystemKey is not null)
            .ToDictionary(node => node.SystemKey!, StringComparer.Ordinal);
        var selectedKey = SelectedLog?.SystemKey;
        var desired = nodes.Select(node => CreateDetectedNode(
            node,
            existing.GetValueOrDefault(DetectedKey(node.Key))?.IsExpanded ?? false)).ToArray();

        group.Children.Clear();
        foreach (var node in desired)
            group.Children.Add(node);

        if (selectedKey is not null)
            SelectedLog = desired.FirstOrDefault(node => node.SystemKey == selectedKey);
        OnPropertyChanged(nameof(LogTree));
    }

    private static LogNode CreateDetectedNode(DetectedProtectionNode node, bool isExpanded)
    {
        var key = DetectedKey(node.Key);
        if (node.Selection is not { Rules.Count: > 0 } selection)
        {
            return new LogNode(
                node.Name,
                isDynamic: true,
                description: node.Description,
                systemKey: key,
                action: LogNodeAction.Informational)
            { IsExpanded = isExpanded };
        }

        var channel = selection.Rules[0].ChannelName;
        return new LogNode(
            node.Name,
            selection,
            channel,
            filterIds: null,
            description: node.Description,
            systemKey: key)
        { IsExpanded = isExpanded };
    }

    private static string DetectedKey(string key) => "detected-protection:" + key;

    private void ExportAnalysisSummary()
    {
        var snapshot = Analysis.CreateExportSnapshot();
        if (snapshot is null || _disposed || _exportCoordinator.IsRunning)
            return;

        var destination = _dialogs.SelectAnalysisExport();
        if (destination is not null)
            TrackTask(_exportCoordinator.StartAnalysisAsync(snapshot, destination));
    }

    private void DisposeAnalysis()
    {
        Analysis.ExportRequested -= ExportAnalysisSummary;
        Analysis.Dispose();
    }
}
