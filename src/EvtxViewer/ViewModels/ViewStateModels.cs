using System.Collections.ObjectModel;
using System.IO;
using EvtxViewer.Core;
using EvtxViewer.Models;

namespace EvtxViewer.ViewModels;

public sealed class SeverityToggle(
    EventSeverity severity,
    bool initial,
    Action<bool> onChange) : ViewModelBase
{
    public EventSeverity Severity { get; } = severity;
    private bool _isChecked = initial;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (Set(ref _isChecked, value))
                onChange(value);
        }
    }
}

public sealed class ColumnToggle(
    string key,
    string header,
    bool initial) : ViewModelBase
{
    public string Key { get; } = key;
    public string Header { get; } = header;
    private bool _isVisible = initial;

    public bool IsVisible
    {
        get => _isVisible;
        set => Set(ref _isVisible, value);
    }
}

public sealed class LogNode : ViewModelBase
{
    public LogNode(
        string name,
        string? channelName = null,
        bool isGroup = false,
        bool isDynamic = false,
        string? customQuery = null,
        string? filterIds = null,
        string? description = null,
        string? systemKey = null,
        LogNodeAction? action = null)
    {
        Name = name;
        ChannelName = channelName;
        IsGroup = isGroup;
        IsDynamic = isDynamic;
        CustomQuery = customQuery;
        FilterIds = filterIds;
        Description = description;
        SystemKey = systemKey;
        Action = action ?? (isGroup ? LogNodeAction.Group : LogNodeAction.LoadChannel);
    }

    internal LogNode(
        string name,
        AnalysisPresetSelection preset,
        string channelName,
        string? filterIds,
        string description,
        string systemKey)
        : this(name, channelName, filterIds: filterIds, description: description,
            systemKey: systemKey, action: LogNodeAction.ApplyAnalysisSelection) =>
        Preset = preset;

    public string Name { get; }
    public string? ChannelName { get; }
    public bool IsGroup { get; }
    public bool IsDynamic { get; }
    public string? CustomQuery { get; }
    public string? FilterIds { get; }
    public string? Description { get; }
    public string? SystemKey { get; }
    public LogNodeAction Action { get; }
    internal AnalysisPresetSelection? Preset { get; }

    public string ToolTipText =>
        string.IsNullOrEmpty(Description)
            ? IsGroup ? "Grupo de logs" : "Clique para carregar: " + Name
            : FilterIds is not null
                ? $"{Description}\nIDs: {FilterIds}"
                : Description;

    public ObservableCollection<LogNode> Children { get; } = [];
    private bool _isExpanded;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }
}

public enum LogNodeAction
{
    Group,
    LoadChannel,
    ApplyAnalysisSelection,
    Informational
}

public sealed record LoadRequest
{
    public LoadKind Kind { get; init; }
    public string Source { get; init; } = string.Empty;
    public string CanonicalSource { get; init; } = string.Empty;
    public string SourceDisplay { get; init; } = string.Empty;
    public string CacheKey { get; init; } = string.Empty;
    public bool IsLocalMachine { get; init; }
    public string? FilterIds { get; init; }
    internal AnalysisPresetSelection? AnalysisSelection { get; init; }

    public static LoadRequest ForFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return new LoadRequest
        {
            Kind = LoadKind.File,
            Source = fullPath,
            CanonicalSource = fullPath,
            SourceDisplay = "Arquivo: " + Path.GetFileName(fullPath),
            CacheKey = "file:" + fullPath,
            IsLocalMachine = false
        };
    }

    public static LoadRequest ForLocalChannel(string channel)
    {
        var canonicalChannel = channel.Trim();
        return new LoadRequest
        {
            Kind = LoadKind.Channel,
            Source = canonicalChannel,
            CanonicalSource = canonicalChannel,
            SourceDisplay = "Maquina local: " + canonicalChannel,
            CacheKey = $"local:{Environment.MachineName}:channel:{canonicalChannel}",
            IsLocalMachine = true
        };
    }
}

public enum LoadKind
{
    File,
    Channel
}

public sealed class EventIdCount(int id, int count) : ViewModelBase
{
    public int EventId { get; } = id;
    public int Count { get; } = count;
    public string Display => $"{EventId,-8} {Count,6}";
    public string ToolTipText =>
        $"EventID {EventId}: {Count} ocorrencias. Clique 2x para filtrar so por este ID.";
}

internal sealed class FilterSnapshot
{
    public string SearchText { get; init; } = string.Empty;
    public string ExcludeText { get; init; } = string.Empty;
    public string IdFilterText { get; init; } = string.Empty;
    public string ExcludeIdFilterText { get; init; } = string.Empty;
    public string ProviderFilterText { get; init; } = string.Empty;
    public int MinOccurrences { get; init; }
    public string? AnalysisSelectionId { get; init; }
    internal AnalysisPresetSelection? AnalysisSelection { get; init; }
    public bool[] Severities { get; init; } = [];
}
