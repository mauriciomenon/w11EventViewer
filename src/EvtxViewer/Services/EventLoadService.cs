using System.Diagnostics;
using EvtxViewer.Models;
using EvtxViewer.Storage;

namespace EvtxViewer.Services;

internal sealed class EventLoadService(
    EventCache cache,
    Action<string> log)
{
    private const int BatchSize = 1000;

    public Task<EventLoadResult> LoadAsync(
        Func<CancellationToken, IEnumerable<EventRecord>> producer,
        string loadKey,
        string sourceVersion,
        Task previousLoad,
        Func<CacheLoad, Task> loadStarted,
        Func<int, Task> progressChanged,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => LoadCoreAsync(
                producer,
                loadKey,
                sourceVersion,
                previousLoad,
                loadStarted,
                progressChanged,
                cancellationToken),
            CancellationToken.None);

    private async Task<EventLoadResult> LoadCoreAsync(
        Func<CancellationToken, IEnumerable<EventRecord>> producer,
        string loadKey,
        string sourceVersion,
        Task previousLoad,
        Func<CacheLoad, Task> loadStarted,
        Func<int, Task> progressChanged,
        CancellationToken cancellationToken)
    {
        CacheLoad? load = null;
        try
        {
            try
            {
                await previousLoad.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.WriteLine(
                    "Carga anterior terminou com erro: " + ex.Message);
            }

            cancellationToken.ThrowIfCancellationRequested();
            load = cache.BeginLoad(loadKey, sourceVersion);
            await loadStarted(load).ConfigureAwait(false);

            var count = 0;
            var batch = new List<EventRecord>(BatchSize);
            foreach (var record in producer(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                batch.Add(record);
                count++;
                if (batch.Count < BatchSize)
                    continue;

                cache.InsertBatch(load, batch, cancellationToken);
                batch.Clear();
                await progressChanged(count).ConfigureAwait(false);
            }

            if (batch.Count > 0)
                cache.InsertBatch(load, batch, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            cache.CompleteLoad(load);
            return new EventLoadResult(load, count);
        }
        catch
        {
            if (load is not null)
                AbortIncompleteLoad(load);
            throw;
        }
    }

    private void AbortIncompleteLoad(CacheLoad load)
    {
        try
        {
            cache.AbortLoad(load);
        }
        catch (Exception ex)
        {
            Trace.WriteLine(
                "Falha ao descartar carga incompleta: " + ex);
            log("ERRO ao descartar carga incompleta: " + ex.Message);
        }
    }
}

internal sealed record EventLoadResult(CacheLoad Load, int Count);
