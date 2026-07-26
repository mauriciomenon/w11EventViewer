using EvtxViewer.Core;
using EvtxViewer.Models;
using EvtxViewer.Storage;

namespace EvtxViewer.Services;

internal sealed class EventQueryService(EventCache cache)
{
    public Task<EventQueryResult> QueryAsync(
        CacheLoad load,
        EventFilter filter,
        int minOccurrences,
        EventSort sort,
        EventPageCursor? cursor,
        bool includeSummary,
        int pageSize,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => Query(
                load,
                filter,
                minOccurrences,
                sort,
                cursor,
                includeSummary,
                pageSize,
                cancellationToken),
            cancellationToken);

    private EventQueryResult Query(
        CacheLoad load,
        EventFilter filter,
        int minOccurrences,
        EventSort sort,
        EventPageCursor? cursor,
        bool includeSummary,
        int pageSize,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (records, nextCursor) = cache.PageAfter(
            load,
            cursor,
            pageSize,
            filter,
            minOccurrences,
            sort,
            cancellationToken);
        if (!includeSummary)
            return new EventQueryResult(0, 0, records, nextCursor, null);

        var rawCount = cache.Count(
            load,
            cancellationToken: cancellationToken);
        var matchedCount = cache.Count(
            load,
            filter,
            minOccurrences,
            cancellationToken);
        var eventIds = cache.CountEventIds(
            load,
            filter,
            minOccurrences,
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new EventQueryResult(
            rawCount,
            matchedCount,
            records,
            nextCursor,
            eventIds);
    }
}

internal sealed record EventQueryResult(
    int RawCount,
    int MatchedCount,
    IReadOnlyList<EventRecord> Records,
    EventPageCursor? Cursor,
    IReadOnlyList<(int EventId, int Count)>? EventIds);
