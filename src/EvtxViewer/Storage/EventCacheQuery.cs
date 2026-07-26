using System.Text;
using EvtxViewer.Core;
using EvtxViewer.Models;
using Microsoft.Data.Sqlite;

namespace EvtxViewer.Storage;

internal static class EventCacheQuery
{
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
        AppendSet(where, command, "event_id", "$eventId", filter.EventIds, exclude: false);
        AppendSet(where, command, "event_id", "$excludedEventId", filter.ExcludeEventIds, exclude: true);
        AppendSeverities(where, command, filter.Severities);
        AppendProviders(where, command, filter.Providers);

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
            where.Append("""
                 AND (
                    contains_ordinal_nocase(provider, $search)
                    OR contains_ordinal_nocase(message, $search)
                    OR contains_ordinal_nocase(xml, $search)
                )
                """);
            command.Parameters.AddWithValue("$search", search);
        }

        var exclude = filter.ExcludeText.Trim();
        if (exclude.Length > 0)
        {
            where.Append("""
                 AND NOT (
                    contains_ordinal_nocase(provider, $exclude)
                    OR contains_ordinal_nocase(message, $exclude)
                    OR contains_ordinal_nocase(xml, $exclude)
                )
                """);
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
            var dimensions = new List<string>(4);
            AppendStringSet(
                dimensions,
                command,
                "log_name COLLATE ORDINAL_NOCASE",
                $"$analysisLog{clauseIndex}_",
                clause.LogNames);
            AppendStringSet(
                dimensions,
                command,
                "provider COLLATE ORDINAL_NOCASE",
                $"$analysisProvider{clauseIndex}_",
                clause.Providers);
            AppendAnalysisEventIds(dimensions, command, clause.EventIds, clauseIndex);
            AppendMessageTerms(dimensions, command, clause.MessageTerms, clauseIndex);

            if (dimensions.Count == 0)
                throw new ArgumentException(
                    "Analysis clause must contain at least one dimension.",
                    nameof(clauses));

            clauseConditions.Add("(" + string.Join(" AND ", dimensions) + ")");
        }

        where.Append(" AND (").AppendJoin(" OR ", clauseConditions).Append(')');
    }

    private static void AppendStringSet(
        List<string> dimensions,
        SqliteCommand command,
        string column,
        string parameterPrefix,
        IReadOnlySet<string>? values)
    {
        if (values is not { Count: > 0 })
            return;

        var parameters = new List<string>(values.Count);
        var valueIndex = 0;
        foreach (var value in values)
        {
            var parameter = parameterPrefix + valueIndex++;
            parameters.Add(parameter);
            command.Parameters.AddWithValue(parameter, value);
        }
        dimensions.Add(column + " IN (" + string.Join(',', parameters) + ")");
    }

    private static void AppendAnalysisEventIds(
        List<string> dimensions,
        SqliteCommand command,
        IReadOnlySet<int>? eventIds,
        int clauseIndex)
    {
        if (eventIds is not { Count: > 0 })
            return;

        var parameters = new List<string>(eventIds.Count);
        var valueIndex = 0;
        foreach (var eventId in eventIds)
        {
            var parameter = $"$analysisEventId{clauseIndex}_{valueIndex++}";
            parameters.Add(parameter);
            command.Parameters.AddWithValue(parameter, eventId);
        }
        dimensions.Add("event_id IN (" + string.Join(',', parameters) + ")");
    }

    private static void AppendMessageTerms(
        List<string> dimensions,
        SqliteCommand command,
        IReadOnlyList<string>? terms,
        int clauseIndex)
    {
        if (terms is not { Count: > 0 })
            return;

        var conditions = new List<string>(terms.Count * 3);
        for (var valueIndex = 0; valueIndex < terms.Count; valueIndex++)
        {
            var parameter = $"$analysisTerm{clauseIndex}_{valueIndex}";
            command.Parameters.AddWithValue(parameter, terms[valueIndex]);
            conditions.Add($"contains_ordinal_nocase(provider, {parameter})");
            conditions.Add($"contains_ordinal_nocase(message, {parameter})");
            conditions.Add($"contains_ordinal_nocase(xml, {parameter})");
        }
        dimensions.Add("(" + string.Join(" OR ", conditions) + ")");
    }

    private static void AppendSeverities(
        StringBuilder where,
        SqliteCommand command,
        IReadOnlySet<EventSeverity>? severities)
    {
        if (severities is null)
            return;
        if (severities.Count == 0)
        {
            where.Append(" AND 0=1");
            return;
        }

        var conditions = new List<string>(severities.Count);
        var index = 0;
        foreach (var severity in severities)
        {
            if (severity == EventSeverity.Information)
            {
                conditions.Add("level NOT IN (1,2,3,5)");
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
        where.Append(" AND (").AppendJoin(" OR ", conditions).Append(')');
    }

    private static void AppendProviders(
        StringBuilder where,
        SqliteCommand command,
        IReadOnlySet<string>? providers)
    {
        if (providers is not { Count: > 0 })
            return;

        var parameters = new List<string>(providers.Count);
        var index = 0;
        foreach (var provider in providers)
        {
            var parameter = "$provider" + index++;
            parameters.Add(parameter);
            command.Parameters.AddWithValue(parameter, provider);
        }
        where.Append(" AND provider COLLATE ORDINAL_NOCASE IN (")
             .AppendJoin(',', parameters)
             .Append(')');
    }

    private static void AppendSet(
        StringBuilder where,
        SqliteCommand command,
        string column,
        string parameterPrefix,
        IReadOnlySet<int>? values,
        bool exclude)
    {
        if (values is not { Count: > 0 })
            return;

        var parameters = new List<string>(values.Count);
        var index = 0;
        foreach (var value in values)
        {
            var parameter = parameterPrefix + index++;
            parameters.Add(parameter);
            command.Parameters.AddWithValue(parameter, value);
        }
        where.Append(exclude ? " AND " : " AND ")
             .Append(column)
             .Append(exclude ? " NOT IN (" : " IN (")
             .AppendJoin(',', parameters)
             .Append(')');
    }
}
