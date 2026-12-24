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

    /// <summary>
    /// O mesmo provider aparece com varios IDs, em canais diferentes e com caixa diferente:
    /// reaproveitar a classificacao por canal e provider nao pode mudar nenhuma linha.
    /// </summary>
    [Fact]
    public async Task Classificacao_ProvidersRepetidos_MantemOResultadoConhecido()
    {
        const string defender = "Microsoft-Windows-Windows Defender";
        const string defenderChannel = "Microsoft-Windows-Windows Defender/Operational";
        const string auditing = "Microsoft-Windows-Security-Auditing";
        var load = Load(
            Record(defenderChannel, defender, 1000),
            Record(defenderChannel, defender, 1116),
            Record(defenderChannel, defender.ToUpperInvariant(), 1116),
            Record(defenderChannel, defender, 9999),
            Record("Application", defender, 2000),
            Record("Outro/Canal", defender, 1116),
            Record("Application", "Avast Antivirus", 1, "scan finished"),
            Record("Application", "Avast Antivirus", 2, "sem termo"),
            Record("System", "Avast Antivirus", 41, "quarantine"),
            Record("Security", auditing, 4624),
            Record("Security", auditing, 5152),
            Record("System", "Service Control Manager", 7031),
            Record("System", "Outro", 41));

        var result = await AnalyzeAsync(load);

        Assert.Equal(
            [
                "canais antivirus: Application, Microsoft-Windows-Windows Defender/Operational, System",
                "canais avast: Application, System",
                "canais firewall: Security",
                "canais microsoft-defender: Application, Microsoft-Windows-Windows Defender/Operational",
                "canais power: System",
                "canais security: Security",
                "canais services: System",
                "canais system: System",
                "categoria antivirus/definitions=1: antivirus-legacy-definitions",
                "categoria antivirus/detection=3: antivirus-legacy-detection, defender-detection",
                "categoria antivirus/general=4: sem filtro",
                "categoria antivirus/quarantine=1: avast-quarantine",
                "categoria antivirus/scan=2: defender-scan, avast-scan",
                "categoria firewall/blocked=1: firewall-blocked",
                "categoria power/restarts=2: power-restarts",
                "categoria security/logons=1: security-logons",
                "categoria services/crash=1: services-crash",
                "categoria system/kernel=2: system-kernel",
                "categoria system/services=1: system-services",
                "familia antivirus=8: antivirus-legacy-detection, antivirus-legacy-definitions, defender-scan, defender-detection, avast-scan, avast-quarantine",
                "familia firewall=1: firewall-blocked",
                "familia power=2: power-restarts",
                "familia security=1: security-logons",
                "familia services=1: services-crash",
                "familia system=3: system-services, system-kernel",
                "produto avast=3: avast-scan, avast-quarantine",
                "produto microsoft-defender=5: antivirus-legacy-detection, antivirus-legacy-definitions, defender-scan, defender-detection",
                "providers avast: 1",
                "providers microsoft-defender: 1"
            ],
            Describe(result).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task EventoSemCanal_DeProdutoConhecido_NaoDerrubaAAnalise()
    {
        var load = Load(Record(string.Empty, "Avast Antivirus", 1, "scan finished"));

        var result = await AnalyzeAsync(load);

        Assert.Equal(1, Assert.Single(result.Products).Count);
        Assert.Equal("Eventos gerais", Assert.Single(result.Categories).DisplayName);
    }

    private static IEnumerable<string> Describe(EventAnalysisResult result) =>
        result.Families.Select(item => Describe("familia", item))
            .Concat(result.Products.Select(item => Describe("produto", item)))
            .Concat(result.Categories.Select(item => Describe("categoria", item)))
            .Concat(result.FamilyChannels.Select(pair => $"canais {pair.Key}: {string.Join(", ", pair.Value)}"))
            .Concat(result.ProductChannels.Select(pair => $"canais {pair.Key}: {string.Join(", ", pair.Value)}"))
            .Concat(result.ProductProviders.Select(pair => $"providers {pair.Key}: {pair.Value.Count}"));

    private static string Describe(string kind, AnalysisCount item) =>
        $"{kind} {item.Id}={item.Count}: "
        + string.Join(", ", item.Selection?.Rules.Select(rule => rule.Id) ?? ["sem filtro"]);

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
