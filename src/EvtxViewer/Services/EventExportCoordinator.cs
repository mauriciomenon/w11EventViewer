using System.Diagnostics;
using System.IO;
using EvtxViewer.Core;
using EvtxViewer.Storage;

namespace EvtxViewer.Services;

internal sealed record EventExportSnapshot(
    CacheLoad Load,
    EventQuerySpec Query,
    EventSort Sort);

internal sealed class EventExportCoordinator(
    CachedEventExporter exporter,
    AnalysisSummaryExporter analysisSummaryExporter,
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
                snapshot.Query,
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
                snapshot.Query,
                destination,
                token),
            count => $"IDs exportados: {count} unicos.",
            count => $"Export IDs: {count} IDs -> {Path.GetFileName(destination)}",
            "Falha export IDs: ",
            "ERRO export IDs: ");

    public Task StartAnalysisAsync(
        AnalysisExportSnapshot snapshot,
        string destination) =>
        StartAsync(
            "Exportando resumo da analise...",
            token => analysisSummaryExporter.ExportAsync(snapshot, destination, token),
            count => $"Resumo exportado: {count:N0} eventos no escopo.",
            count => $"Resumo da analise: {count} eventos -> {Path.GetFileName(destination)}",
            "Falha export resumo: ",
            "ERRO export resumo: ");

    public void Cancel()
    {
        CancellationTokenSource? cancellation;
        lock (_sync)
        {
            if (_state != ExportState.Running || _cancellation is null)
                return;

            _state = ExportState.CancellationRequested;
            cancellation = _cancellation;
        }

        CancelSafely(cancellation, "Cancel");
        NotifyStateChangedSafely("Cancel");
    }

    public void Supersede()
    {
        CancellationTokenSource? cancellation;
        lock (_sync)
        {
            ++_generation;
            cancellation = _cancellation;
            _cancellation = null;
            if (cancellation is not null)
                _state = ExportState.Superseded;
        }

        if (cancellation is null)
            return;

        CancelSafely(cancellation, "Supersede");
        NotifyStateChangedSafely("Supersede");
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
        CancellationTokenSource? previous;
        long generation;
        lock (_sync)
        {
            generation = ++_generation;
            previous = _cancellation;
            _cancellation = cancellation;
            _state = ExportState.Running;
        }

        CancelSafely(previous, "replacement");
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
                NotifyStateChangedSafely("cleanup");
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

    private void CancelSafely(
        CancellationTokenSource? cancellation,
        string operation)
    {
        if (cancellation is null)
            return;

        try
        {
            cancellation.Cancel();
        }
        catch (Exception ex)
        {
            ReportCallbackFailure(
                $"callback de cancelamento ({operation})",
                ex);
        }
    }

    private void NotifyStateChangedSafely(string operation)
    {
        try
        {
            stateChanged();
        }
        catch (Exception ex)
        {
            ReportCallbackFailure(
                $"callback de estado ({operation})",
                ex);
        }
    }

    private void ReportCallbackFailure(string callback, Exception exception)
    {
        var message = $"ERRO {callback}: {exception}";
        Trace.WriteLine(message);
        try
        {
            log(message);
        }
        catch (Exception logException)
        {
            Trace.WriteLine(
                $"ERRO callback de log ao registrar {callback}: {logException}");
        }
    }

    private enum ExportState
    {
        Idle,
        Running,
        CancellationRequested,
        Superseded
    }
}
