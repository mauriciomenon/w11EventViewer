using EvtxViewer.Core;
using EvtxViewer.Models;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>
/// Testes do mapeamento Level (Windows) -> Severity (app).
/// Logica pura, deterministica - alvo ideal de teste unitario.
/// </summary>
public class EventLevelTests
{
    [Theory]
    [InlineData((byte)EventLevel.Critical, EventSeverity.Critical)]
    [InlineData((byte)EventLevel.Error, EventSeverity.Error)]
    [InlineData((byte)EventLevel.Warning, EventSeverity.Warning)]
    [InlineData((byte)EventLevel.Verbose, EventSeverity.Verbose)]
    [InlineData((byte)EventLevel.Informational, EventSeverity.Information)]
    [InlineData((byte)EventLevel.LogAlways, EventSeverity.Information)] // LogAlways -> Information (fallback)
    public void ToSeverity_mapeia_valores_canonicos_do_windows(byte level, EventSeverity expected)
    {
        Assert.Equal(expected, EventLevel.ToSeverity(level));
    }

    [Theory]
    [InlineData((byte)99)] // valor desconhecido
    [InlineData((byte)200)]
    public void ToSeverity_fallback_para_information_quando_desconhecido(byte level)
    {
        Assert.Equal(EventSeverity.Information, EventLevel.ToSeverity(level));
    }

    [Fact]
    public void DisplayName_retorna_label_legivel()
    {
        Assert.Equal("Critical", EventLevel.DisplayName((byte)EventLevel.Critical));
        Assert.Equal("Error", EventLevel.DisplayName((byte)EventLevel.Error));
        Assert.Equal("Information", EventLevel.DisplayName((byte)EventLevel.Informational));
        Assert.Equal("Level 99", EventLevel.DisplayName(99));
    }

    [Fact]
    public void AllSeverities_tem_5_valores_em_ordem_decrescente()
    {
        Assert.Equal(5, EventLevel.AllSeverities.Count);
        Assert.Equal(EventSeverity.Critical, EventLevel.AllSeverities[0]);
        Assert.Equal(EventSeverity.Verbose, EventLevel.AllSeverities[^1]);
    }
}
