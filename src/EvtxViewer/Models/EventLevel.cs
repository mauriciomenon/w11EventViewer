namespace EvtxViewer.Models;

/// <summary>
/// Mapeamento entre os valores numericos de Level do Windows Event Log
/// e a severidade agregada do app. Baseado em EVT level values.
/// </summary>
public static class EventLevel
{
    public const byte LogAlways = 0;
    public const byte Critical = 1;
    public const byte Error = 2;
    public const byte Warning = 3;
    public const byte Informational = 4;
    public const byte Verbose = 5;

    /// <summary>Converte o byte Level do Windows para severidade agregada.</summary>
    public static EventSeverity ToSeverity(byte level) => level switch
    {
        Critical => EventSeverity.Critical,
        Error => EventSeverity.Error,
        Warning => EventSeverity.Warning,
        Verbose => EventSeverity.Verbose,
        _ => EventSeverity.Information // LogAlways + Informational + desconhecidos
    };

    /// <summary>Label curto exibido na coluna Level.</summary>
    public static string DisplayName(byte level) => level switch
    {
        Critical => "Critical",
        Error => "Error",
        Warning => "Warning",
        Informational => "Information",
        Verbose => "Verbose",
        LogAlways => "LogAlways",
        _ => $"Level {level}"
    };

    /// <summary>Lista de severidades para o seletor de filtro (ordem decrescente de severidade).</summary>
    public static readonly IReadOnlyList<EventSeverity> AllSeverities =
        [EventSeverity.Critical, EventSeverity.Error, EventSeverity.Warning,
         EventSeverity.Information, EventSeverity.Verbose];
}
