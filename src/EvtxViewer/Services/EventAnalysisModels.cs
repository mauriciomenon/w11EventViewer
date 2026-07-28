using EvtxViewer.Core;

namespace EvtxViewer.Services;

internal enum AnalysisScope
{
    FullLoad,
    CurrentFilter
}

internal sealed record EventAnalysisSignal(
    string LogName,
    string Provider,
    int EventId,
    byte Level,
    int Hour,
    int Count);

internal sealed record AnalysisCount(
    string Id,
    string DisplayName,
    int Count,
    AnalysisPresetSelection? Selection);

internal sealed record EventAnalysisResult(
    int TotalCount,
    int ScopedCount,
    IReadOnlyList<AnalysisCount> Families,
    IReadOnlyList<AnalysisCount> Products,
    IReadOnlyList<AnalysisCount> Categories,
    IReadOnlyList<AnalysisCount> Providers,
    IReadOnlyList<AnalysisCount> EventIds,
    IReadOnlyList<AnalysisCount> Hours,
    IReadOnlyDictionary<string, IReadOnlyList<string>> FamilyChannels,
    IReadOnlyDictionary<string, IReadOnlyList<string>> ProductChannels,
    IReadOnlyDictionary<string, IReadOnlyList<string>> ProductProviders);
