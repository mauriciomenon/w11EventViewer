using System.IO;
using System.Text.Json;
using EvtxViewer.Core;
using EvtxViewer.Models;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>
/// Testes do ExportService: escape CSV (RFC4180) e round-trip JSON.
/// Contrato de exportacao - cobrir bem.
/// </summary>
public class ExportServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ExportServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "evtxviewer_tests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { /* best effort */ }
    }

    private static EventRecord Sample() => new()
    {
        RecordId = 7103,
        TimeCreated = new DateTime(2026, 7, 24, 10, 30, 0),
        EventId = 7103,
        ProviderName = "Microsoft-Windows-Kernel",
        LevelDisplayName = "Error",
        LogName = "System",
        MachineName = "PC-TESTE",
        Message = "Mensagem de teste",
        Xml = "<Event/>"
    };

    // ---- EscapeCsvField ----

    [Theory]
    [InlineData("simples", "simples")]
    [InlineData("com virgula, aqui", "\"com virgula, aqui\"")]
    [InlineData("com \"aspas\"", "\"com \"\"aspas\"\"\"")]
    [InlineData("linha1\r\nlinha2", "\"linha1\r\nlinha2\"")]
    public void EscapeCsvField_aplica_rfc4180(string input, string expected)
    {
        Assert.Equal(expected, ExportService.EscapeCsvField(input));
    }

    // ---- ToCsv ----

    [Fact]
    public void ToCsv_gera_header_e_linhas()
    {
        var path = Path.Combine(_tempDir, "out.csv");
        ExportService.ToCsv([Sample(), Sample()], path);
        var lines = File.ReadAllLines(path);
        // header + 2 linhas
        Assert.Equal(3, lines.Length);
        Assert.Contains("RecordId", lines[0]);
        Assert.Contains("7103", lines[1]);
    }

    [Fact]
    public void ToCsv_escapa_campos_com_virgula()
    {
        var path = Path.Combine(_tempDir, "out.csv");
        var e = Sample();
        e.Message = "mensagem, com virgula";
        ExportService.ToCsv([e], path);
        var content = File.ReadAllText(path);
        Assert.Contains("\"mensagem, com virgula\"", content);
    }

    // ---- ToJson ----

    [Fact]
    public void ToJson_gera_array_valido()
    {
        var path = Path.Combine(_tempDir, "out.json");
        ExportService.ToJson([Sample()], path);
        var json = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(1, doc.RootElement.GetArrayLength());
        var first = doc.RootElement[0];
        Assert.Equal(7103, first.GetProperty("eventId").GetInt32());
        Assert.Equal("Microsoft-Windows-Kernel", first.GetProperty("providerName").GetString());
    }

    [Fact]
    public void ToJson_round_trip_preserva_campos_principais()
    {
        var path = Path.Combine(_tempDir, "out.json");
        var original = Sample();
        ExportService.ToJson([original], path);
        var json = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(json);
        var e = doc.RootElement[0];
        Assert.Equal(original.EventId, e.GetProperty("eventId").GetInt32());
        Assert.Equal(original.ProviderName, e.GetProperty("providerName").GetString());
        Assert.Equal(original.LogName, e.GetProperty("logName").GetString());
        Assert.Equal(original.MachineName, e.GetProperty("machineName").GetString());
        Assert.Equal(original.Message, e.GetProperty("message").GetString());
    }
}
