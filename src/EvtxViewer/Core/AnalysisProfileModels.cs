namespace EvtxViewer.Core;

internal enum AnalysisConfidence
{
    Exact,
    Textual,
    Uncatalogued
}

internal sealed record AnalysisFamilyProfile(
    string Id,
    string DisplayName,
    int Order,
    bool AlwaysVisible);

internal sealed record AnalysisProductProfile(
    string Id,
    string DisplayName,
    IReadOnlyList<string> NameAliases);

internal sealed record AnalysisEventRule(
    string Id,
    string FamilyId,
    string CategoryId,
    string CategoryName,
    string DisplayName,
    string? ProductId,
    string ChannelName,
    IReadOnlyList<string> ProviderAliases,
    IReadOnlySet<int> EventIds,
    IReadOnlyList<string> MessageTerms,
    AnalysisConfidence Confidence,
    bool ShowInNavigation,
    string Description);

internal sealed record AnalysisPresetSelection(
    string Id,
    string DisplayName,
    IReadOnlyList<AnalysisEventRule> Rules);
