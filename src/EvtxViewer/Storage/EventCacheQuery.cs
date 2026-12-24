using System.Text;
using EvtxViewer.Core;
using EvtxViewer.Models;
using Microsoft.Data.Sqlite;

namespace EvtxViewer.Storage;

internal static class EventCacheQuery
{
    private const string EventIdColumn = "event_id";
    private const string LogColumn = "log_name COLLATE ORDINAL_NOCASE";
    private const string ProviderColumn = "provider COLLATE ORDINAL_NOCASE";

    // Onde a busca textual procura; vale para "contem", "nao contem" e termos da analise.
    private static readonly string[] TextColumns = ["provider", "message", "xml"];

    // Informacao e todo nivel que nao e critico, erro, aviso nem detalhado (0, 4 e os fora da tabela).
    private static readonly string InformationCondition =
        $"level NOT IN ({EventLevel.Critical},{EventLevel.Error},{EventLevel.Warning},{EventLevel.Verbose})";

    public static string BuildWhere(
        SqliteCommand command,
        CacheLoad load,
        EventQuerySpec? query)
    {
        var where = new StringBuilder("load_key=$loadKey AND generation=$generation");
        command.Parameters.AddWithValue("$loadKey", load.LoadKey);
        command.Parameters.AddWithValue("$generation", load.Generation);

        if (query is null)
            return where.ToString();

        AppendFilter(where, command, query.ManualFilter);
        AppendAnyOf(where, command, query.AnalysisClauses);

        if (query.MinOccurrences > 0)
        {
            where.Append("""
                 AND event_id IN (
                    SELECT event_id
                    FROM events
                    WHERE load_key=$loadKey AND generation=$generation
                    GROUP BY event_id
                    HAVING COUNT(*) >= $minOccurrences
                )
                """);
            command.Parameters.AddWithValue("$minOccurrences", query.MinOccurrences);
        }

        return where.ToString();
    }

    private static void AppendFilter(
        StringBuilder where,
        SqliteCommand command,
        EventFilter filter)
    {
        AppendCondition(where, InList(command, EventIdColumn, "$eventId", filter.EventIds));
        AppendCondition(
            where,
            InList(command, EventIdColumn, "$excludedEventId", filter.ExcludeEventIds, exclude: true));
        AppendCondition(where, Severities(command, filter.Severities));
        AppendCondition(where, InList(command, ProviderColumn, "$provider", filter.Providers));

        if (filter.FromTime is { } from)
        {
            where.Append(" AND time_ticks >= $fromTicks");
            command.Parameters.AddWithValue("$fromTicks", from.Ticks);
        }

        if (filter.ToTime is { } to)
        {
            where.Append(" AND time_ticks <= $toTicks");
            command.Parameters.AddWithValue("$toTicks", to.Ticks);
        }

        var search = filter.SearchText.Trim();
        if (search.Length > 0)
        {
            where.Append(" AND ").Append(TextMatch("$search"));
            command.Parameters.AddWithValue("$search", search);
        }

        var exclude = filter.ExcludeText.Trim();
        if (exclude.Length > 0)
        {
            where.Append(" AND NOT ").Append(TextMatch("$exclude"));
            command.Parameters.AddWithValue("$exclude", exclude);
        }
    }

    private static void AppendAnyOf(
        StringBuilder where,
        SqliteCommand command,
        IReadOnlyList<EventMatchClause> clauses)
    {
        if (clauses.Count == 0)
            return;

        var clauseConditions = new List<string>(clauses.Count);
        for (var clauseIndex = 0; clauseIndex < clauses.Count; clauseIndex++)
        {
            var clause = clauses[clauseIndex];
            string?[] candidates =
            [
                InList(command, LogColumn, $"$analysisLog{clauseIndex}_", clause.LogNames),
                InList(command, ProviderColumn, $"$analysisProvider{clauseIndex}_", clause.Providers),
                InList(command, EventIdColumn, $"$analysisEventId{clauseIndex}_", clause.EventIds),
                MessageTerms(command, clause.MessageTerms, clauseIndex),
            ];
            var dimensions = candidates.Where(condition => condition is not null).ToArray();

            if (dimensions.Length == 0)
                throw new ArgumentException(
                    "Analysis clause must contain at least one dimension.",
                    nameof(clauses));

            clauseConditions.Add("(" + string.Join(" AND ", dimensions) + ")");
        }

        where.Append(" AND (").AppendJoin(" OR ", clauseConditions).Append(')');
    }

    private static void AppendCondition(StringBuilder where, string? condition)
    {
        if (condition is not null)
            where.Append(" AND ").Append(condition);
    }

    /// <summary>Condicao "coluna IN (...)" com um parametro por valor; null quando nao ha valores.</summary>
    private static string? InList<T>(
        SqliteCommand command,
        string column,
        string parameterPrefix,
        IReadOnlyCollection<T>? values,
        bool exclude = false)
        where T : notnull
    {
        if (values is not { Count: > 0 })
            return null;

        var parameters = new List<string>(values.Count);
        foreach (var value in values)
        {
            var parameter = parameterPrefix + parameters.Count;
            parameters.Add(parameter);
            command.Parameters.AddWithValue(parameter, value);
        }
        return column + (exclude ? " NOT IN (" : " IN (") + string.Join(',', parameters) + ")";
    }

    private static string TextMatch(string parameter) =>
        "(" + string.Join(
            " OR ",
            TextColumns.Select(column => $"contains_ordinal_nocase({column}, {parameter})")) + ")";

    private static string? MessageTerms(
        SqliteCommand command,
        IReadOnlyList<string>? terms,
        int clauseIndex)
    {
        if (terms is not { Count: > 0 })
            return null;

        var conditions = new List<string>(terms.Count);
        for (var valueIndex = 0; valueIndex < terms.Count; valueIndex++)
        {
            var parameter = $"$analysisTerm{clauseIndex}_{valueIndex}";
            command.Parameters.AddWithValue(parameter, terms[valueIndex]);
            conditions.Add(TextMatch(parameter));
        }
        return "(" + string.Join(" OR ", conditions) + ")";
    }

    private static string? Severities(
        SqliteCommand command,
        IReadOnlySet<EventSeverity>? severities)
    {
        if (severities is null)
            return null;
        if (severities.Count == 0)
            return "0=1";

        var conditions = new List<string>(severities.Count);
        var index = 0;
        foreach (var severity in severities)
        {
            if (severity == EventSeverity.Information)
            {
                conditions.Add(InformationCondition);
                continue;
            }

            var parameter = "$severity" + index++;
            conditions.Add("level=" + parameter);
            command.Parameters.AddWithValue(parameter, severity switch
            {
                EventSeverity.Critical => EventLevel.Critical,
                EventSeverity.Error => EventLevel.Error,
                EventSeverity.Warning => EventLevel.Warning,
                EventSeverity.Verbose => EventLevel.Verbose,
                _ => EventLevel.Informational
            });
        }
        return "(" + string.Join(" OR ", conditions) + ")";
    }
}
