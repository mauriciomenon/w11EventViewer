using System.Xml.Linq;

namespace EvtxViewer.Models;

/// <summary>
/// DTO de um evento lido de um arquivo .evtx. Imutavel apos criacao.
/// Mensagem e XML sao carregados sob demanda (lazy) pelo ViewModel.
/// </summary>
public sealed class EventRecord
{
    public long RecordId { get; init; }
    public DateTime TimeCreated { get; init; }
    public int EventId { get; init; }
    public int? Qualifiers { get; init; }
    public string ProviderName { get; init; } = string.Empty;
    public string ProviderGuid { get; init; } = string.Empty;
    public string LogName { get; init; } = string.Empty;
    public string MachineName { get; init; } = string.Empty;
    public string UserName { get; init; } = string.Empty;
    public byte Level { get; init; }
    public string LevelDisplayName { get; init; } = string.Empty;
    public int? Opcode { get; init; }
    public int? Task { get; init; }
    public string OpcodeDisplayName { get; init; } = string.Empty;
    public string TaskDisplayName { get; init; } = string.Empty;
    public string? Message { get; set; }
    public string Xml { get; set; } = string.Empty;

    public EventSeverity Severity => EventLevel.ToSeverity(Level);

    public string EventIdDisplay => Qualifiers.HasValue
        ? $"{EventId} (Q{Qualifiers.Value})"
        : EventId.ToString();
}

/// <summary>Severidade agregada para cores e filtros.</summary>
public enum EventSeverity
{
    Verbose = 0,
    Information = 1,
    Warning = 2,
    Error = 3,
    Critical = 4
}
