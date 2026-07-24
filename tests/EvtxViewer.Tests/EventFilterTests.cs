using EvtxViewer.Core;
using EvtxViewer.Models;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>
/// Testes do EventFilter: combinacao AND de predicados, parse de IDs, descricao.
/// Logica central de negocio - cobrir bem.
/// </summary>
public class EventFilterTests
{
    private static EventRecord Make(
        int id = 1, EventSeverity sev = EventSeverity.Information,
        string provider = "Microsoft", string message = "",
        DateTime? time = null, string xml = "") =>
        new()
        {
            RecordId = 1,
            TimeCreated = time ?? new DateTime(2026, 7, 24, 10, 0, 0),
            EventId = id,
            ProviderName = provider,
            Message = message,
            Xml = xml,
            Level = sev switch
            {
                EventSeverity.Critical => EventLevel.Critical,
                EventSeverity.Error => EventLevel.Error,
                EventSeverity.Warning => EventLevel.Warning,
                EventSeverity.Verbose => EventLevel.Verbose,
                _ => EventLevel.Informational
            }
        };

    // ---- IsEmpty ----

    [Fact]
    public void IsEmpty_true_quando_sem_criterios()
    {
        Assert.True(new EventFilter().IsEmpty);
    }

    [Fact]
    public void IsEmpty_false_quando_tem_busca()
    {
        Assert.False(new EventFilter { SearchText = "abc" }.IsEmpty);
    }

    // ---- Matches: filtro vazio aceita tudo ----

    [Fact]
    public void Matches_filtro_vazio_aceita_tudo()
    {
        var f = new EventFilter();
        Assert.True(f.Matches(Make()));
        Assert.True(f.Matches(Make(sev: EventSeverity.Critical)));
    }

    // ---- Matches: EventId ----

    [Fact]
    public void Matches_por_id_exato()
    {
        var f = new EventFilter { EventIds = new HashSet<int> { 7103 } };
        Assert.True(f.Matches(Make(id: 7103)));
        Assert.False(f.Matches(Make(id: 7104)));
    }

    [Fact]
    public void Matches_por_id_lista_multiplos()
    {
        var f = new EventFilter { EventIds = new HashSet<int> { 7103, 4624, 4634 } };
        Assert.True(f.Matches(Make(id: 4624)));
        Assert.False(f.Matches(Make(id: 9999)));
    }

    // ---- Matches: Severity ----

    [Fact]
    public void Matches_por_severidade()
    {
        var f = new EventFilter
        {
            Severities = new HashSet<EventSeverity> { EventSeverity.Critical, EventSeverity.Error }
        };
        Assert.True(f.Matches(Make(sev: EventSeverity.Critical)));
        Assert.True(f.Matches(Make(sev: EventSeverity.Error)));
        Assert.False(f.Matches(Make(sev: EventSeverity.Warning)));
    }

    // ---- Matches: Provider ----

    [Fact]
    public void Matches_por_provider_case_insensitive()
    {
        var f = new EventFilter
        {
            Providers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Microsoft-Windows-Kernel" }
        };
        Assert.True(f.Matches(Make(provider: "microsoft-windows-kernel"))); // lowercase
        Assert.True(f.Matches(Make(provider: "MICROSOFT-Windows-Kernel"))); // mixed
        Assert.False(f.Matches(Make(provider: "OutroProvider")));
    }

    // ---- Matches: combinacao AND ----

    [Fact]
    public void Matches_AND_de_id_e_severidade()
    {
        var f = new EventFilter
        {
            EventIds = new HashSet<int> { 7103 },
            Severities = new HashSet<EventSeverity> { EventSeverity.Critical }
        };
        Assert.True(f.Matches(Make(id: 7103, sev: EventSeverity.Critical)));
        Assert.False(f.Matches(Make(id: 7103, sev: EventSeverity.Warning))); // id ok mas sev errada
        Assert.False(f.Matches(Make(id: 9999, sev: EventSeverity.Critical))); // sev ok mas id errado
    }

    // ---- Matches: SearchText ----

    [Fact]
    public void Matches_busca_textual_no_message()
    {
        var f = new EventFilter { SearchText = "falha" };
        Assert.True(f.Matches(Make(message: "Houve uma falha no sistema.")));
        Assert.False(f.Matches(Make(message: "Tudo ok.")));
    }

    [Fact]
    public void Matches_busca_textual_case_insensitive()
    {
        var f = new EventFilter { SearchText = "FALHA" };
        Assert.True(f.Matches(Make(message: "houve uma falha")));
    }

    [Fact]
    public void Matches_busca_cai_no_xml_se_message_vazia()
    {
        var f = new EventFilter { SearchText = "ImagePath" };
        Assert.True(f.Matches(Make(xml: "<Event><Data Name='ImagePath'>C:\\x.exe</Data></Event>")));
    }

    [Fact]
    public void Matches_busca_tambem_no_provider()
    {
        var f = new EventFilter { SearchText = "kernel" };
        Assert.True(f.Matches(Make(provider: "Microsoft-Windows-Kernel-General")));
    }

    // ---- Matches: intervalo de tempo ----

    [Fact]
    public void Matches_por_intervalo_de_tempo()
    {
        var f = new EventFilter
        {
            FromTime = new DateTime(2026, 7, 24, 0, 0, 0),
            ToTime = new DateTime(2026, 7, 24, 23, 59, 59)
        };
        Assert.True(f.Matches(Make(time: new DateTime(2026, 7, 24, 12, 0, 0))));
        Assert.False(f.Matches(Make(time: new DateTime(2026, 7, 23, 12, 0, 0)))); // antes
        Assert.False(f.Matches(Make(time: new DateTime(2026, 7, 25, 12, 0, 0)))); // depois
    }

    // ---- ParseIds ----

    [Theory]
    [InlineData("7103", new[] { 7103 })]
    [InlineData("7103,4624", new[] { 7103, 4624 })]
    [InlineData("7103;4624", new[] { 7103, 4624 })]
    [InlineData("7103, 4624, 9999", new[] { 7103, 4624, 9999 })]
    [InlineData("  7103 , 4624  ", new[] { 7103, 4624 })]
    public void ParseIds_parse_lista_de_ids(string input, int[] expected)
    {
        var ids = EventFilter.ParseIds(input);
        Assert.NotNull(ids);
        Assert.Equal(expected.OrderBy(x => x), ids!.Order());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("xyz,abc")]
    public void ParseIds_retorna_null_para_entrada_invalida(string? input)
    {
        Assert.Null(EventFilter.ParseIds(input));
    }

    // ---- Description ----

    [Fact]
    public void Description_sem_filtro_retorna_padrao()
    {
        Assert.Equal("sem filtro", new EventFilter().Description());
    }

    [Fact]
    public void Description_combina_criterios_ativos()
    {
        var f = new EventFilter
        {
            EventIds = new HashSet<int> { 7103 },
            Severities = new HashSet<EventSeverity> { EventSeverity.Error }
        };
        var desc = f.Description();
        Assert.Contains("ID=7103", desc);
        Assert.Contains("Level=Error", desc);
        Assert.Contains(" AND ", desc);
    }
}
