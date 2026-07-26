using System.IO;
using EvtxViewer.Core;
using EvtxViewer.Storage;

namespace EvtxViewer.Services;

internal sealed record EventExportSnapshot(
    CacheLoad Load,
    EventFilter Filter,
    int MinOccurrences,
    EventSort Sort);

internal sealed class EventExportCoordinator(
    CachedEventExporter exporter,
    Func<Action, Task> invokeOnUiAsync,
    Action<string> setStatus,
    Action<string> log,
    Action stateChanged)
{
    private readonly object _sync = new();
    private CancellationTokenSource? _cancellation;
    private long _generation;
    private ExportState _state;

    public bool IsRunning
    {
        get
        {
            lock (_sync)
                return _state is ExportState.Running or ExportState.CancellationRequested;
        }
    }

    public Task StartEventsAsync(
        EventExportSnapshot snapshot,
        string extension,
        string destination) =>
        StartAsync(
            "Exportando resultado completo...",
            token => exporter.ExportEventsAsync(
                snapshot.Load,
                snapshot.Filter,
                snapshot.MinOccurrences,
                snapshot.Sort,
                extension,
                destination,
                token),
            count => $"Exportado {count:N0} eventos.",
            count => $"Export {extension}: {count} eventos -> {Path.GetFileName(destination)}",
            "Falha export: ",
            "ERRO export: ");

    public Task StartIdsAsync(
        EventExportSnapshot snapshot,
        string destination) =>
        StartAsync(
            "Exportando contagem de IDs...",
            token => exporter.ExportIdsAsync(
                snapshot.Load,
                snapshot.Filter,
                snapshot.MinOccurrences,
                destination,
                token),
            count => $"IDs exportados: {count} unicos.",
            count => $"Export IDs: {count} IDs -> {Path.GetFileName(destination)}",
            "Falha export IDs: ",
            "ERRO export IDs: ");

    public void Cancel()
    {
        lock (_sync)
        {
            if (_state != ExportState.Running || _cancellation is null)
                return;

            _state = ExportState.CancellationRequested;
            _cancellation.Cancel();
        }
        stateChanged();
    }

    public void Supersede()
    {
        var changed = false;
        lock (_sync)
        {
            ++_generation;
            if (_cancellation is not null)
            {
                _state = ExportState.Superseded;
                _cancellation.Cancel();
                _cancellation = null;
                changed = true;
            }
        }

        if (changed)
            stateChanged();
    }

    private Task StartAsync(
        string runningStatus,
        Func<CancellationToken, Task<int>> export,
        Func<int, string> successStatus,
        Func<int, string> successLog,
        string failureStatusPrefix,
        string failureLogPrefix)
    {
        var cancellation = new CancellationTokenSource();
        long generation;
        lock (_sync)
        {
            generation = ++_generation;
            if (_cancellation is not null)
            {
                _state = ExportState.Superseded;
                _cancellation.Cancel();
            }
            _cancellation = cancellation;
            _state = ExportState.Running;
        }

        return RunAsync(
            generation,
            cancellation,
            runningStatus,
            export,
            successStatus,
            successLog,
            failureStatusPrefix,
            failureLogPrefix);
    }

    private async Task RunAsync(
        long generation,
        CancellationTokenSource cancellation,
        string runningStatus,
        Func<CancellationToken, Task<int>> export,
        Func<int, string> successStatus,
        Func<int, string> successLog,
        string failureStatusPrefix,
        string failureLogPrefix)
    {
        try
        {
            setStatus(runningStatus);
            stateChanged();
            var count = await export(cancellation.Token).ConfigureAwait(false);
            await PublishAsync(generation, cancellation, () =>
            {
                if (_state == ExportState.CancellationRequested)
                {
                    setStatus("Exportacao cancelada.");
                    return;
                }

                setStatus(successStatus(count));
                log(successLog(count));
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (
            ex is OperationCanceledException || cancellation.IsCancellationRequested)
        {
            await PublishAsync(
                    generation,
                    cancellation,
                    () => setStatus("Exportacao cancelada."))
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await PublishAsync(generation, cancellation, () =>
            {
                setStatus(failureStatusPrefix + ex.Message);
                log(failureLogPrefix + ex);
            }).ConfigureAwait(false);
        }
        finally
        {
            await CleanupAsync(generation, cancellation).ConfigureAwait(false);
        }
    }

    private Task PublishAsync(
        long generation,
        CancellationTokenSource cancellation,
        Action publish) =>
        invokeOnUiAsync(() =>
        {
            lock (_sync)
            {
                if (IsCurrent(generation, cancellation))
                    publish();
            }
        });

    private async Task CleanupAsync(
        long generation,
        CancellationTokenSource cancellation)
    {
        var wasCurrent = false;
        var wasCancellationRequested = false;
        lock (_sync)
        {
            if (IsCurrent(generation, cancellation))
            {
                wasCancellationRequested =
                    _state == ExportState.CancellationRequested;
                _cancellation = null;
                _state = ExportState.Idle;
                wasCurrent = true;
            }
        }

        try
        {
            if (!wasCurrent)
                return;

            await invokeOnUiAsync(() =>
            {
                if (wasCancellationRequested)
                {
                    lock (_sync)
                    {
                        if (generation == _generation)
                            setStatus("Exportacao cancelada.");
                    }
                }
                stateChanged();
            }).ConfigureAwait(false);
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private bool IsCurrent(
        long generation,
        CancellationTokenSource cancellation) =>
        generation == _generation
        && ReferenceEquals(_cancellation, cancellation);

    private enum ExportState
    {
        Idle,
        Running,
        CancellationRequested,
        Superseded
    }
}
