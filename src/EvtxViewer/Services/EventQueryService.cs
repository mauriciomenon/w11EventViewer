using EvtxViewer.Core;
using EvtxViewer.Models;
using EvtxViewer.Storage;

namespace EvtxViewer.Services;

internal sealed class EventQueryService(EventCache cache)
{
    public Task<EventQueryResult> QueryAsync(
        CacheLoad load,
        EventQuerySpec query,
        EventSort sort,
        EventPageCursor? cursor,
        bool includeSummary,
        int pageSize,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => Query(
                load,
                query,
                sort,
                cursor,
                includeSummary,
                pageSize,
                cancellationToken),
            cancellationToken);

    private EventQueryResult Query(
        CacheLoad load,
        EventQuerySpec query,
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
            query,
            sort,
            cancellationToken);
        if (!includeSummary)
            return new EventQueryResult(0, 0, records, nextCursor, null);

        var rawCount = cache.Count(
            load,
            cancellationToken: cancellationToken);
        var eventIds = cache.CountEventIds(
            load,
            query,
            cancellationToken);
        // Os grupos por EventID somam o total filtrado: uma varredura a menos com o mesmo filtro.
        var matchedCount = eventIds.Sum(entry => entry.Count);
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
