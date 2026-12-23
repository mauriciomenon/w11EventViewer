using System.IO;
using EvtxViewer.Core;
using EvtxViewer.Models;
using EvtxViewer.Storage;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>
/// O filtro existe duas vezes: em SQL (o que o aplicativo usa) e em memoria
/// (<see cref="EventQuerySpec.Matches"/>). Cada caso roda os dois sobre os mesmos registros e
/// exige o mesmo resultado; mudanca no esquema ou na consulta do cache passa por aqui.
/// </summary>
public sealed class EventCacheQueryParityTests : IDisposable
{
    private const int RecordCount = 240;
    private const int MinOccurrences = 45;
    private static readonly DateTime Start = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly int[] EventIds = [1001, 1002, 1003, 4624, 7036];
    private static readonly string[] Providers = ["Service Control Manager", "provider-A", "Provider-B", "MsiInstaller"];
    private static readonly string[] Logs = ["System", "Application", "Security"];
    private static readonly string[] Messages =
    [
        "The service entered the running state.",
        "Error: connection refused",
        "ERRO de leitura no disco",
        "Falha de conexão com o servidor",
        "Instalação concluída",
    ];

    private static readonly IReadOnlyList<EventRecord> Source =
        Enumerable.Range(1, RecordCount).Select(Record).ToArray();

    private static readonly Dictionary<string, EventQuerySpec> Cases = new()
    {
        ["sem filtro"] = Manual(new EventFilter()),
        ["busca na mensagem"] = Manual(new EventFilter { SearchText = "error" }),
        ["busca com acento"] = Manual(new EventFilter { SearchText = "CONEXÃO" }),
        ["busca no provider"] = Manual(new EventFilter { SearchText = "control manager" }),
        ["busca so no xml"] = Manual(new EventFilter { SearchText = "marca7" }),
        ["busca com espacos em volta"] = Manual(new EventFilter { SearchText = "  disco  " }),
        ["nao contem"] = Manual(new EventFilter { ExcludeText = "erro" }),
        ["ids"] = Manual(new EventFilter { EventIds = new HashSet<int> { 1001, 4624 } }),
        ["ids excluidos"] = Manual(new EventFilter { ExcludeEventIds = new HashSet<int> { 1002 } }),
        ["severidade erro"] = Manual(new EventFilter { Severities = new HashSet<EventSeverity> { EventSeverity.Error } }),
        ["severidade informacao e detalhado"] = Manual(new EventFilter
        {
            Severities = new HashSet<EventSeverity> { EventSeverity.Information, EventSeverity.Verbose },
        }),
        ["severidade critico e aviso"] = Manual(new EventFilter
        {
            Severities = new HashSet<EventSeverity> { EventSeverity.Critical, EventSeverity.Warning },
        }),
        ["nenhuma severidade"] = Manual(new EventFilter { Severities = new HashSet<EventSeverity>() }),
        ["provider sem diferenciar caixa"] = Manual(new EventFilter { Providers = new HashSet<string> { "PROVIDER-a" } }),
        ["a partir de"] = Manual(new EventFilter { FromTime = Start.AddMinutes(100) }),
        ["ate"] = Manual(new EventFilter { ToTime = Start.AddMinutes(100) }),
        ["intervalo"] = Manual(new EventFilter { FromTime = Start.AddMinutes(50), ToTime = Start.AddMinutes(60) }),
        ["combinado"] = Manual(new EventFilter
        {
            SearchText = "erro",
            ExcludeText = "refused",
            ExcludeEventIds = new HashSet<int> { 7036 },
            Severities = new HashSet<EventSeverity> { EventSeverity.Error, EventSeverity.Warning },
            FromTime = Start.AddMinutes(10),
        }),
        ["analise por log"] = Analysis(new EventMatchClause { LogNames = new HashSet<string> { "system" } }),
        ["analise por provider"] = Analysis(new EventMatchClause { Providers = new HashSet<string> { "msiinstaller" } }),
        ["analise por id"] = Analysis(new EventMatchClause { EventIds = new HashSet<int> { 7036 } }),
        ["analise por termos"] = Analysis(new EventMatchClause { MessageTerms = ["refused", "instalação"] }),
        ["analise com duas clausulas"] = Analysis(
            new EventMatchClause { LogNames = new HashSet<string> { "Security" }, EventIds = new HashSet<int> { 4624 } },
            new EventMatchClause { Providers = new HashSet<string> { "Provider-B" }, MessageTerms = ["disco"] }),
        ["analise mais filtro manual"] = new EventQuerySpec(
            new EventFilter { ExcludeText = "running" },
            0,
            [new EventMatchClause { LogNames = new HashSet<string> { "Application" } }],
            "analise"),
        ["minimo de ocorrencias"] = new EventQuerySpec(
            new EventFilter { SearchText = "erro" }, MinOccurrences, [], string.Empty),
    };

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "w11EventViewer-tests-" + Guid.NewGuid().ToString("N"));
    private readonly EventCache _cache;
    private readonly CacheLoad _load;

    public EventCacheQueryParityTests()
    {
        Directory.CreateDirectory(_directory);
        _cache = new EventCache(Path.Combine(_directory, "cache.sqlite"));
        _load = _cache.BeginLoad("test:parity", "v1");
        _cache.InsertBatch(_load, Source.ToList(), CancellationToken.None);
        _cache.CompleteLoad(_load);
    }

    public void Dispose()
    {
        _cache.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    public static TheoryData<string> CaseNames() => new(Cases.Keys);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void SqlFilter_MatchesInMemoryFilter(string caseName)
    {
        var spec = Cases[caseName];
        var expected = Expected(spec);

        Assert.Equal(expected, _cache.Enumerate(_load, spec).Select(record => record.RecordId));
        Assert.Equal(expected.Length, _cache.Count(_load, spec));
        Assert.Equal(expected.Length, _cache.CountEventIds(_load, spec).Sum(entry => entry.Count));
    }

    [Fact]
    public void AnalysisSignals_GroupByLogProviderEventLevelAndHour()
    {
        var expected = Source
            .GroupBy(record => (
                record.LogName, record.ProviderName, record.EventId, record.Level, record.TimeCreated.Hour))
            .Select(group => new EventAnalysisSignal(
                group.Key.LogName,
                group.Key.ProviderName,
                group.Key.EventId,
                group.Key.Level,
                group.Key.Hour,
                group.Count()))
            .ToHashSet();

        var actual = _cache.AggregateAnalysisSignals(_load);

        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(expected, actual.ToHashSet());
        Assert.Contains(actual, signal => signal.Hour > 0);
    }

    [Fact]
    public void AnalysisSignals_HourIsTheClockHourOnAnyDay()
    {
        // 37 h entre registros: passa pelas 24 horas do dia em dias, meses e anos diferentes,
        // com 29 de fevereiro no caminho. Os registros dos outros casos ficam so entre 0h e 4h.
        const int hoursBetweenRecords = 37;
        const int recordCount = 480;
        var first = new DateTime(2024, 2, 28, 0, 59, 59, DateTimeKind.Utc);
        var records = Enumerable.Range(0, recordCount)
            .Select(index => new EventRecord
            {
                RecordId = index + 1,
                TimeCreated = first.AddHours(index * hoursBetweenRecords),
                EventId = 1,
                ProviderName = "provider",
                LogName = "System",
            })
            .ToList();
        var load = _cache.BeginLoad("test:hours", "v1");
        _cache.InsertBatch(load, records, CancellationToken.None);
        _cache.CompleteLoad(load);

        var expected = records
            .GroupBy(record => record.TimeCreated.Hour)
            .ToDictionary(group => group.Key, group => group.Count());
        var actual = _cache.AggregateAnalysisSignals(load)
            .ToDictionary(signal => signal.Hour, signal => signal.Count);

        Assert.Equal(24, expected.Count);
        Assert.Contains(records, record => record.TimeCreated is { Month: 2, Day: 29 });
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void PageAfter_WalksTheWholeResultInSortOrder()
    {
        const int pageSize = 37;
        var spec = Cases["busca na mensagem"];
        var sort = new EventSort(EventSortField.ProviderName, Descending: true);
        var expected = _cache.Enumerate(_load, spec, sort).Select(record => record.RecordId).ToArray();

        var paged = new List<long>();
        EventPageCursor? cursor = null;
        while (true)
        {
            var (records, next) = _cache.PageAfter(_load, cursor, pageSize, spec, sort);
            if (records.Count == 0)
                break;
            paged.AddRange(records.Select(record => record.RecordId));
            cursor = next;
        }

        Assert.True(expected.Length > pageSize);
        Assert.Equal(expected, paged);
    }

    [Fact]
    public void Cases_AreNotTrivial()
    {
        // Um caso que devolve tudo ou nada nao distingue filtro certo de filtro ignorado.
        var trivial = Cases
            .Where(entry => entry.Key is not ("sem filtro" or "nenhuma severidade"))
            .Where(entry => Expected(entry.Value).Length is 0 or RecordCount)
            .Select(entry => entry.Key);

        Assert.Empty(trivial);
    }

    private static long[] Expected(EventQuerySpec spec)
    {
        var frequentIds = Source
            .GroupBy(record => record.EventId)
            .Where(group => group.Count() >= spec.MinOccurrences)
            .Select(group => group.Key)
            .ToHashSet();
        return Source
            .Where(record => frequentIds.Contains(record.EventId) && spec.Matches(record))
            .Select(record => record.RecordId)
            .ToArray();
    }

    private static EventQuerySpec Manual(EventFilter filter) => new(filter, 0, [], string.Empty);

    private static EventQuerySpec Analysis(params EventMatchClause[] clauses) =>
        new(new EventFilter(), 0, clauses, "analise");

    private static EventRecord Record(int id) => new()
    {
        RecordId = id,
        TimeCreated = Start.AddMinutes(id),
        EventId = EventIds[id * 3 % 11 % EventIds.Length],
        ProviderName = Providers[id % Providers.Length],
        LogName = Logs[id % Logs.Length],
        MachineName = "HOST",
        Level = (byte)(id % 6),
        LevelDisplayName = EventLevel.DisplayName((byte)(id % 6)),
        Message = id % 13 == 0 ? null : Messages[id % Messages.Length],
        Xml = $"<Event><Data>marca{id % 9}</Data></Event>",
    };
}
