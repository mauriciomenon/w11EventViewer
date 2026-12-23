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

    internal CacheLoad Complete(string key)
    {
        var load = _cache.BeginLoad(key, Version);
        _cache.InsertBatch(load, [Record(1)]);
        _cache.CompleteLoad(load);
        return load;
    }

    private static string Key(int index) => "test:" + index;

    internal static EventRecord Record(int id) => new()
    {
        RecordId = id,
        TimeCreated = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(id),
        EventId = 1,
        ProviderName = "Provider",
        LogName = "Application",
        MachineName = "HOST",
        Level = 4,
        Xml = "<Event/>",
    };
}
