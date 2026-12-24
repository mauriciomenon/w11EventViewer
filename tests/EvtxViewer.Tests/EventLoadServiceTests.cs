using System.IO;
using EvtxViewer.Models;
using EvtxViewer.Services;
using EvtxViewer.Storage;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>
/// A carga le e grava ao mesmo tempo, com um canal no meio. Estes testes fixam o contrato:
/// nada se perde, a ordem da fonte se mantem, e falha ou cancelamento nao publicam carga.
/// </summary>
public sealed class EventLoadServiceTests : IDisposable
{
    // Dois lotes cheios e um parcial.
    private const int RecordCount = 2500;
    private const string LoadKey = "test:source";
    private const string SourceVersion = "v1";
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    // Tempo dado a uma carga que devolveria cedo demais para ela aparecer terminada.
    private static readonly TimeSpan StillRunningProbe = TimeSpan.FromMilliseconds(300);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "w11EventViewer-tests-" + Guid.NewGuid().ToString("N"));
    private readonly EventCache _cache;
    private readonly EventLoadService _loader;

    public EventLoadServiceTests()
    {
        Directory.CreateDirectory(_directory);
        _cache = new EventCache(Path.Combine(_directory, "cache.sqlite"));
        _loader = new EventLoadService(_cache, _ => { });
    }

    public void Dispose()
    {
        _cache.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task LoadAsync_StoresEveryRecordInSourceOrder()
    {
        var progress = new List<int>();

        var result = await LoadAsync(_ => Records(RecordCount), progress.Add);

        Assert.Equal(RecordCount, result.Count);
        Assert.Equal(RecordCount, _cache.Count(result.Load));
        Assert.Equal(
            Enumerable.Range(1, RecordCount).Select(i => (long)i),
            _cache.Enumerate(result.Load).Select(record => record.RecordId));
        Assert.Equal([1000, 2000], progress);
        Assert.NotNull(_cache.TryGetCompletedLoad(LoadKey, SourceVersion));
    }

    [Fact]
    public async Task LoadAsync_ProducerFailure_PropagatesAndPublishesNothing()
    {
        static IEnumerable<EventRecord> Failing()
        {
            foreach (var record in Records(1500))
                yield return record;
            throw new InvalidOperationException("leitura falhou");
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => LoadAsync(_ => Failing(), _ => { }));

        Assert.Equal("leitura falhou", error.Message);
        Assert.Null(_cache.TryGetCompletedLoad(LoadKey, SourceVersion));
    }

    [Fact]
    public async Task LoadAsync_Cancellation_StopsTheReaderBeforeReturning()
    {
        using var cancellation = new CancellationTokenSource();
        var readerStopped = false;

        IEnumerable<EventRecord> Endless(CancellationToken token)
        {
            try
            {
                for (var id = 1; ; id++)
                {
                    token.ThrowIfCancellationRequested();
                    yield return Record(id);
                }
            }
            finally
            {
                readerStopped = true;
            }
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => LoadAsync(
                Endless,
                count =>
                {
                    if (count >= 2000)
                        cancellation.Cancel();
                },
                cancellation.Token));

        Assert.True(readerStopped);
        Assert.Null(_cache.TryGetCompletedLoad(LoadKey, SourceVersion));
    }

    [Fact]
    public async Task LoadAsync_Cancellation_DoesNotReturnWhileTheReaderIsStillStopping()
    {
        using var cancellation = new CancellationTokenSource();
        using var readerStopping = new ManualResetEventSlim();
        using var letReaderStop = new ManualResetEventSlim();

        IEnumerable<EventRecord> Endless(CancellationToken token)
        {
            try
            {
                for (var id = 1; ; id++)
                {
                    token.ThrowIfCancellationRequested();
                    yield return Record(id);
                }
            }
            finally
            {
                // O leitor real fecha os handles nativos aqui; o teste o segura neste ponto.
                readerStopping.Set();
                letReaderStop.Wait(WaitLimit);
            }
        }

        var load = LoadAsync(
            Endless,
            count =>
            {
                if (count >= 2000)
                    cancellation.Cancel();
            },
            cancellation.Token);

        Assert.True(readerStopping.Wait(WaitLimit));
        Assert.NotSame(load, await Task.WhenAny(load, Task.Delay(StillRunningProbe)));

        letReaderStop.Set();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);
    }

    private Task<EventLoadResult> LoadAsync(
        Func<CancellationToken, IEnumerable<EventRecord>> producer,
        Action<int> progress,
        CancellationToken cancellationToken = default) =>
        _loader.LoadAsync(
            producer,
            LoadKey,
            SourceVersion,
            Task.CompletedTask,
            _ => Task.CompletedTask,
            count =>
            {
                progress(count);
                return Task.CompletedTask;
            },
            cancellationToken);

    private static IEnumerable<EventRecord> Records(int count) =>
        Enumerable.Range(1, count).Select(Record);

    private static EventRecord Record(int id) => new()
    {
        RecordId = id,
        TimeCreated = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(id),
        EventId = 1000 + (id % 7),
        ProviderName = "Provider" + (id % 3),
        LogName = "Application",
        MachineName = "HOST",
        Level = 4,
        LevelDisplayName = "Informacao",
        Message = "mensagem " + id,
        Xml = "<Event/>",
    };
}
