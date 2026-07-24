using System.Globalization;
using System.Xml.Linq;
using EvtxViewer.Models;

namespace EvtxViewer.Core;

/// <summary>
/// Extrai campos do XML do evento (saida do EvtRender com EvtRenderEventXml).
/// Tolerante a campos ausentes/corrompidos: nunca lanca, retorna defaults.
/// </summary>
internal static class EventXmlParser
{
    public record Parsed(
        long RecordId,
        DateTime TimeCreated,
        int EventId,
        int? Qualifiers,
        string ProviderName,
        string ProviderGuid,
        string LogName,
        string MachineName,
        byte Level,
        string LevelDisplayName,
        int? Opcode,
        int? Task,
        string OpcodeDisplayName,
        string TaskDisplayName,
        string SecurityUserId);

    public static Parsed Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        var root = doc.Root ?? throw new InvalidOperationException("XML sem root.");
        // Namespace tipico: Event
        var ns = root.GetDefaultNamespace();

        var sys = root.Element(ns + "System");
        XNamespace evtNs = "http://schemas.microsoft.com/win/2004/08/events/event";

        string provider = sys?.Element(evtNs + "Provider")?.Attribute("Name")?.Value ?? string.Empty;
        string providerGuid = sys?.Element(evtNs + "Provider")?.Attribute("Guid")?.Value ?? string.Empty;
        string logName = sys?.Element(evtNs + "Channel")?.Value ?? string.Empty;
        long recordId = ParseLong(sys?.Element(evtNs + "EventRecordID")?.Value);
        DateTime time = ParseDateTime(sys?.Element(evtNs + "TimeCreated")?.Attribute("SystemTime")?.Value);

        var idElem = sys?.Element(evtNs + "EventID");
        int eventId = ParseInt(idElem?.Value);
        int? qualifiers = idElem?.Attribute("Qualifiers") is { } a && int.TryParse(a.Value, out var q) ? q : null;

        byte level = ParseByte(sys?.Element(evtNs + "Level")?.Value);
        string levelName = sys?.Element(evtNs + "Level")?.Value ?? string.Empty;
        int? opcode = ParseNullableInt(sys?.Element(evtNs + "Opcode")?.Value);
        int? task = ParseNullableInt(sys?.Element(evtNs + "Task")?.Value);

        string machine = sys?.Element(evtNs + "Computer")?.Value ?? string.Empty;
        string userId = sys?.Element(evtNs + "Security")?.Attribute("UserID")?.Value ?? string.Empty;

        return new Parsed(
            recordId, time, eventId, qualifiers,
            provider, providerGuid, logName, machine,
            level, levelName, opcode, task,
            string.Empty, string.Empty, userId);
    }

    private static int ParseInt(string? s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    private static long ParseLong(string? s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    private static byte ParseByte(string? s) => byte.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : (byte)0;

    private static int? ParseNullableInt(string? s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static DateTime ParseDateTime(string? s)
    {
        if (string.IsNullOrEmpty(s))
            return DateTime.MinValue;
        // Formato ISO 8601 do Windows: 2024-01-15T10:30:00.1234567Z
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            return dt;
        return DateTime.MinValue;
    }
}
