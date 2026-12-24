using System.IO;
using EvtxViewer.Models;
using EvtxViewer.Storage;
using Xunit;

namespace EvtxViewer.Tests;

public sealed class EventCacheRetentionTests : IDisposable
{
    // O cache guarda as 8 cargas concluidas mais recentes.
    private const int Retained = 8;
    private const string Version = "v1";

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "w11EventViewer-tests-" + Guid.NewGuid().ToString("N"));
    private readonly EventCache _cache;

    public EventCacheRetentionTests()
    {
        Directory.CreateDirectory(_directory);
        _cache = new EventCache(Path.Combine(_directory, "cache.sqlite"));
    }

    public void Dispose()
    {
        _cache.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void CompleteLoad_KeepsOnlyTheMostRecentLoads()
    {
        const int excess = 2;
        var loads = Enumerable.Range(0, Retained + excess).Select(index => Complete(Key(index))).ToArray();

        for (var index = 0; index < loads.Length; index++)
        {
            var completed = _cache.TryGetCompletedLoad(Key(index), Version);
            if (index < excess)
                Assert.Null(completed);
            else
                Assert.Equal(1, _cache.Count(Assert.IsType<CacheLoad>(completed)));
        }
    }

    [Fact]
    public void ClearCompletedLoads_RemovesEveryLoadButTheOneKept()
    {
        Complete(Key(0));
        var kept = Complete(Key(1));
        Complete(Key(2));

        var removed = _cache.ClearCompletedLoads(kept);

        Assert.Equal(2, removed);
        Assert.Null(_cache.TryGetCompletedLoad(Key(0), Version));
        Assert.Null(_cache.TryGetCompletedLoad(Key(2), Version));
        Assert.Equal(1, _cache.Count(Assert.IsType<CacheLoad>(_cache.TryGetCompletedLoad(Key(1), Version))));
    }

    [Fact]
    public void ClearCompletedLoads_LeavesALoadInProgressUntouched()
    {
        Complete(Key(0));
        var inProgress = _cache.BeginLoad(Key(1), Version);
        _cache.InsertBatch(inProgress, [Record(1)]);

        var removed = _cache.ClearCompletedLoads(keep: null);

        _cache.InsertBatch(inProgress, [Record(2)]);
        _cache.CompleteLoad(inProgress);
        Assert.Equal(1, removed);
        Assert.Equal(2, _cache.Count(inProgress));
    }

    [Fact]
    public void ClearCompletedLoads_RemovesEventsAndFreePagesAcrossSeveralSteps()
    {
        // A limpeza anda em passos de 2.000 eventos e de 2.048 paginas livres. Duas cargas de
        // 3.000 eventos com 2 KB de XML cada passam dos dois limites.
        const int eventsPerRemovedLoad = 3_000;
        const int keptEvents = 5;
        var largeXml = "<Event>" + new string('x', 2_000) + "</Event>";
        CompleteWith(Key(0), eventsPerRemovedLoad, largeXml);
        var kept = CompleteWith(Key(1), keptEvents, "<Event/>");
        CompleteWith(Key(2), eventsPerRemovedLoad, largeXml);

        var removed = _cache.ClearCompletedLoads(kept);

        Assert.Equal(2, removed);
        Assert.Equal(keptEvents, _cache.Count(kept));
        Assert.Equal(keptEvents, CacheScalar("SELECT COUNT(*) FROM events"));
        Assert.Equal(0, CacheScalar("PRAGMA freelist_count"));

        // O arquivo ja encolheu ate o tamanho que o banco declara: o espaco voltou ao sistema na
        // hora, nao ficou para o proximo checkpoint.
        Assert.Equal(
            CacheScalar("PRAGMA page_count") * CacheScalar("PRAGMA page_size"),
            new FileInfo(Path.Combine(_directory, "cache.sqlite")).Length);
    }

    private CacheLoad CompleteWith(string key, int count, string xml)
    {
        var load = _cache.BeginLoad(key, Version);
        _cache.InsertBatch(load, Enumerable.Range(1, count).Select(id => Record(id, xml)).ToList());
        _cache.CompleteLoad(load);
        return load;
    }

    /// <summary>Le o arquivo do cache por fora, para ver tambem o que nenhuma carga alcanca.</summary>
    private long CacheScalar(string sql)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={Path.Combine(_directory, "cache.sqlite")};Mode=ReadOnly");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    internal CacheLoad Complete(string key)
    {
        var load = _cache.BeginLoad(key, Version);
        _cache.InsertBatch(load, [Record(1)]);
        _cache.CompleteLoad(load);
        return load;
    }

    private static string Key(int index) => "test:" + index;

    internal static EventRecord Record(int id, string xml = "<Event/>") => new()
    {
        RecordId = id,
        TimeCreated = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(id),
        EventId = 1,
        ProviderName = "Provider",
        LogName = "Application",
        MachineName = "HOST",
        Level = 4,
        Xml = xml,
    };
}
