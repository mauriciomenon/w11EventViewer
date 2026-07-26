using System.Collections.Frozen;
using EvtxViewer.Models;

namespace EvtxViewer.Core;

public sealed record EventQuerySpec
{
    public EventQuerySpec(
        EventFilter ManualFilter,
        int MinOccurrences,
        IReadOnlyList<EventMatchClause> AnalysisClauses,
        string AnalysisLabel)
    {
        ArgumentNullException.ThrowIfNull(ManualFilter);
        ArgumentNullException.ThrowIfNull(AnalysisClauses);

        this.ManualFilter = ManualFilter with
        {
            EventIds = ManualFilter.EventIds?.ToFrozenSet(),
            ExcludeEventIds = ManualFilter.ExcludeEventIds?.ToFrozenSet(),
            Severities = ManualFilter.Severities?.ToFrozenSet(),
            Providers = ManualFilter.Providers?.ToFrozenSet(StringComparer.OrdinalIgnoreCase)
        };
        this.MinOccurrences = MinOccurrences;
        this.AnalysisClauses = Array.AsReadOnly(
            AnalysisClauses.Select(CloneClause).ToArray());
        this.AnalysisLabel = AnalysisLabel ?? string.Empty;
    }

    public EventFilter ManualFilter { get; }
    public int MinOccurrences { get; }
    public IReadOnlyList<EventMatchClause> AnalysisClauses { get; }
    public string AnalysisLabel { get; }

    public bool Matches(EventRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return ManualFilter.Matches(record)
            && (AnalysisClauses.Count == 0 || AnalysisClauses.Any(clause => Matches(clause, record)));
    }

    public string Description()
    {
        var manualDescription = ManualFilter.Description();
        if (string.IsNullOrWhiteSpace(AnalysisLabel))
            return manualDescription;

        var analysisDescription = "Analise=\"" + AnalysisLabel + "\"";
        return ManualFilter.IsEmpty
            ? analysisDescription
            : manualDescription + " AND " + analysisDescription;
    }

    private static bool Matches(EventMatchClause clause, EventRecord record)
    {
        if (clause.LogNames is { Count: > 0 }
            && !clause.LogNames.Contains(record.LogName, StringComparer.OrdinalIgnoreCase))
            return false;
        if (clause.Providers is { Count: > 0 }
            && !clause.Providers.Contains(record.ProviderName, StringComparer.OrdinalIgnoreCase))
            return false;
        if (clause.EventIds is { Count: > 0 } && !clause.EventIds.Contains(record.EventId))
            return false;
        if (clause.MessageTerms is { Count: > 0 }
            && !clause.MessageTerms.Any(term => EventFilter.MatchesText(record, term)))
            return false;

        return true;
    }

    private static EventMatchClause CloneClause(EventMatchClause clause)
    {
        ArgumentNullException.ThrowIfNull(clause);
        if ((clause.LogNames is null || clause.LogNames.Count == 0)
            && (clause.Providers is null || clause.Providers.Count == 0)
            && (clause.EventIds is null || clause.EventIds.Count == 0)
            && (clause.MessageTerms is null || clause.MessageTerms.Count == 0))
        {
            throw new ArgumentException(
                "Analysis clause must contain at least one dimension.",
                nameof(AnalysisClauses));
        }

        return new EventMatchClause
        {
            LogNames = clause.LogNames?.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            Providers = clause.Providers?.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            EventIds = clause.EventIds?.ToFrozenSet(),
            MessageTerms = clause.MessageTerms is null
                ? null
                : Array.AsReadOnly(clause.MessageTerms.ToArray())
        };
    }
}
