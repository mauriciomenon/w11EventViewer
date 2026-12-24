using System.Diagnostics;
using System.Threading.Channels;
using EvtxViewer.Models;
using EvtxViewer.Storage;

namespace EvtxViewer.Services;

internal sealed class EventLoadService(
    EventCache cache,
    Action<string> log)
{
    private const int BatchSize = 1000;

    // Lotes lidos e ainda nao gravados; limita a memoria quando a gravacao e mais lenta.
    private const int PendingBatches = 4;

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

            // Leitura e gravacao andam juntas: o leitor enche o canal enquanto este metodo grava.
            var batches = Channel.CreateBounded<List<EventRecord>>(
                new BoundedChannelOptions(PendingBatches) { SingleReader = true, SingleWriter = true });
            using var readerCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var readerToken = readerCancellation.Token;
            var reading = Task.Factory.StartNew(
                () => ReadBatches(producer, batches.Writer, readerToken),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            var count = 0;
            try
            {
                await foreach (var batch in batches.Reader.ReadAllAsync(cancellationToken)
                                   .ConfigureAwait(false))
                {
                    cache.InsertBatch(load, batch, cancellationToken);
                    count += batch.Count;
                    if (batch.Count == BatchSize)
                        await progressChanged(count).ConfigureAwait(false);
                }
            }
            finally
            {
                // O leitor fecha os handles nativos: a carga so termina, ou e descartada, depois
                // que ele parar.
                readerCancellation.Cancel();
                await reading.ConfigureAwait(false);
            }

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

    /// <summary>
    /// Roda numa thread propria e nunca lanca: a falha da leitura fecha o canal com a excecao,
    /// que chega a quem grava depois dos lotes ja lidos.
    /// </summary>
    private static void ReadBatches(
        Func<CancellationToken, IEnumerable<EventRecord>> producer,
        ChannelWriter<List<EventRecord>> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            var batch = new List<EventRecord>(BatchSize);
            foreach (var record in producer(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                batch.Add(record);
                if (batch.Count < BatchSize)
                    continue;

                WriteBatch(writer, batch, cancellationToken);
                batch = new List<EventRecord>(BatchSize);
            }

            if (batch.Count > 0)
                WriteBatch(writer, batch, cancellationToken);
            writer.Complete();
        }
        catch (Exception ex)
        {
            writer.Complete(ex);
        }
    }

    /// <summary>Espera vaga no canal: o leitor nao acumula mais que PendingBatches lotes.</summary>
    private static void WriteBatch(
        ChannelWriter<List<EventRecord>> writer,
        List<EventRecord> batch,
        CancellationToken cancellationToken)
    {
        while (!writer.TryWrite(batch))
        {
            if (!writer.WaitToWriteAsync(cancellationToken).AsTask().GetAwaiter().GetResult())
                throw new OperationCanceledException(cancellationToken);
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
