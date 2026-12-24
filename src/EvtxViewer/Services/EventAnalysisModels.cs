using EvtxViewer.Core;

namespace EvtxViewer.Services;

internal enum AnalysisScope
{
    FullLoad,
    CurrentFilter
}

internal static class AnalysisScopeText
{
    public static string Describe(this AnalysisScope scope) =>
        scope == AnalysisScope.FullLoad ? "Carga completa" : "Filtro atual";
}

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
