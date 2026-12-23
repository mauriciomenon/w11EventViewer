using System.IO;
using EvtxViewer.Core;
using EvtxViewer.Models;
using EvtxViewer.Services;
using EvtxViewer.Storage;
using EvtxViewer.ViewModels;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>
/// Testes da analise sobre um cache SQLite temporario: o que a analise conta
/// tem de ser o que o filtro aplicado na grade devolve.
/// </summary>
public sealed class EventAnalysisServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly EventCache _cache;

    public EventAnalysisServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "evtxviewer_analysis_" + Guid.NewGuid().ToString("N")[..8]);
        _cache = new EventCache(Path.Combine(_tempDir, "events.db"));
    }

    public void Dispose()
    {
        _cache.Dispose();
        Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task SelecaoDaAnalise_ProviderComNomeMaiorQueOAlias_FiltraOsMesmosEventos()
    {
        var load = Load(
            Record("Application", "Symantec AntiVirus Client", 40),
            Record("Application", "Symantec Antivirus", 74),
            Record("Application", "Avast Antivirus Service", 1, "quarantine: arquivo isolado"),
            Record("Application", "Outro Provider", 1, "quarantine: nao e do produto"));

        var result = await AnalyzeAsync(load);

        var selectable = result.Categories.Where(item => item.Selection is not null).ToArray();
        Assert.Equal(2, selectable.Length);
        Assert.All(selectable, item => Assert.Equal(item.Count, CountInGrid(load, item.Selection!)));
        Assert.Equal(2, result.Products.Count);
        Assert.All(result.Products, item => Assert.Equal(item.Count, CountInGrid(load, item.Selection!)));
    }

    [Fact]
    public async Task Categorias_MesmoIdEmFamiliasDiferentes_FicamEmLinhasSeparadas()
    {
        const string update = "Microsoft-Windows-WindowsUpdateClient";
        var load = Load(
            Record("System", update, 19),
            Record("System", update, 19),
            Record("Application", "MsiInstaller", 11707),
            Record("System", update, 20),
            Record("Application", "MsiInstaller", 11708),
            Record("Application", "MsiInstaller", 11708),
            Record("Application", "MsiInstaller", 11708));

        var result = await AnalyzeAsync(load);

        Assert.Equal(
            [
                ("Falha de instalacao - Filtros de Software e Instalacao", 3),
                ("Atualizacoes instaladas com sucesso", 2),
                ("Falha de instalacao - Filtros de Windows Update", 1),
                ("Instalacao concluida", 1)
            ],
            result.Categories.Select(item => (item.DisplayName, item.Count)));
        Assert.All(result.Categories, item => Assert.Equal(item.Count, CountInGrid(load, item.Selection!)));
    }

    private Task<EventAnalysisResult> AnalyzeAsync(CacheLoad load) =>
        new EventAnalysisService(_cache).AnalyzeAsync(
            load,
            new EventQuerySpec(new EventFilter(), 0, [], string.Empty),
            AnalysisScope.FullLoad,
            CancellationToken.None);

    /// <summary>Conta pelo mesmo caminho da grade: selecao, filtro, consulta SQL.</summary>
    private int CountInGrid(CacheLoad load, AnalysisPresetSelection selection)
    {
        using var filters = new EventFilterViewModel(() => { }, () => false);
        filters.ApplyAnalysisSelection(selection);
        return _cache.Count(load, filters.BuildQuerySpec());
    }

    private CacheLoad Load(params EventRecord[] records)
    {
        var load = _cache.BeginLoad("teste", "1");
        _cache.InsertBatch(load, records);
        _cache.CompleteLoad(load);
        return load;
    }

    private static EventRecord Record(
        string logName,
        string provider,
        int eventId,
        string message = "",
        int hour = 10) => new()
        {
            TimeCreated = new DateTime(2026, 7, 24, hour, 30, 0, DateTimeKind.Utc),
            EventId = eventId,
            Level = EventLevel.Informational,
            LogName = logName,
            ProviderName = provider,
            Message = message,
            Xml = "<Event/>"
        };
}
