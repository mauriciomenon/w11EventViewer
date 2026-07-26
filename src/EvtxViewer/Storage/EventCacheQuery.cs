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
        EventFilter? filter,
        int minOccurrences)
    {
        var where = new StringBuilder("load_key=$loadKey AND generation=$generation");
        command.Parameters.AddWithValue("$loadKey", load.LoadKey);
        command.Parameters.AddWithValue("$generation", load.Generation);

        if (filter is not null)
            AppendFilter(where, command, filter);

        if (minOccurrences > 0)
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
            command.Parameters.AddWithValue("$minOccurrences", minOccurrences);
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
