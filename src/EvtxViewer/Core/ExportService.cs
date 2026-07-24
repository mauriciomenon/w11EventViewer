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
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartArray();
        foreach (var e in events)
        {
            writer.WriteStartObject();
            writer.WriteNumber("recordId", e.RecordId);
            writer.WriteString("timeCreated", e.TimeCreated);
            writer.WriteString("providerName", e.ProviderName);
            writer.WriteNumber("eventId", e.EventId);
            if (e.Qualifiers.HasValue) writer.WriteNumber("qualifiers", e.Qualifiers.Value);
            writer.WriteNumber("level", e.Level);
            writer.WriteString("levelDisplayName", e.LevelDisplayName);
            writer.WriteString("logName", e.LogName);
            writer.WriteString("machineName", e.MachineName);
            writer.WriteString("userName", e.UserName);
            if (e.Opcode.HasValue) writer.WriteNumber("opcode", e.Opcode.Value);
            if (e.Task.HasValue) writer.WriteNumber("task", e.Task.Value);
            writer.WriteString("message", e.Message ?? "");
            writer.WriteRawValue("\"xml\":" + JsonSerializer.Serialize(e.Xml, JsonOpts)[..^0], skipInputValidation: true);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.Flush();
    }

    /// <summary>Escape RFC4180: envolve em aspas se tem virgula, aspas ou newline; dobra aspas.</summary>
    public static string EscapeCsvField(string field)
    {
        if (field.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return field;
        return "\"" + field.Replace("\"", "\"\"") + "\"";
    }
}
