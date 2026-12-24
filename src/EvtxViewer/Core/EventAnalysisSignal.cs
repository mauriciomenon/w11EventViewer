namespace EvtxViewer.Core;

/// <summary>Quantidade de eventos por canal, provider, EventId, nivel e hora (UTC).</summary>
internal sealed record EventAnalysisSignal(
    string LogName,
    string Provider,
    int EventId,
    byte Level,
    int Hour,
    int Count);
