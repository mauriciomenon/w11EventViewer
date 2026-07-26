using System.IO;
using System.Text;
using System.Text.Json;
using EvtxViewer.Models;

namespace EvtxViewer.Core;

/// <summary>
/// Exporta eventos filtrados para CSV (escape RFC4180) e JSON (System.Text.Json).
/// Logica pura (testavel). Stream-based para nao estourar memoria.
/// </summary>
public static class ExportService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Colunas padrao do CSV. Ordem importa.</summary>
    public static readonly string[] CsvColumns =
        ["RecordId", "TimeCreated", "ProviderName", "EventId", "Qualifiers",
         "Level", "LevelDisplayName", "LogName", "MachineName", "UserName",
         "Opcode", "Task", "Message"];

    public static void ToCsv(IEnumerable<EventRecord> events, string path)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine(string.Join(",", CsvColumns.Select(EscapeCsvField)));

        foreach (var e in events)
        {
            var row = new object?[]
            {
                e.RecordId,
                e.TimeCreated.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                e.ProviderName,
                e.EventId,
                e.Qualifiers?.ToString() ?? "",
                e.Level,
                e.LevelDisplayName,
                e.LogName,
                e.MachineName,
                e.UserName,
                e.Opcode?.ToString() ?? "",
                e.Task?.ToString() ?? "",
                e.Message ?? ""
            };
            writer.WriteLine(string.Join(",", row.Select(v => EscapeCsvField(v?.ToString() ?? ""))));
        }
    }

    public static void ToJson(IEnumerable<EventRecord> events, string path)
    {
        // Serializa a colecao inteira de uma vez. Mais simples e correto que
        // escrever manualmente no Utf8JsonWriter. Stream-based via SerializeAsync.
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        JsonSerializer.Serialize(stream, events, JsonOpts);
    }

    /// <summary>Neutraliza formulas e aplica escape RFC4180.</summary>
    public static string EscapeCsvField(string field)
    {
        if (field.Length > 0 && field[0] is '=' or '+' or '-' or '@')
            field = "'" + field;

        if (field.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return field;
        return "\"" + field.Replace("\"", "\"\"") + "\"";
    }
}
