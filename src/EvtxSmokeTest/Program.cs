using EvtxViewer.Core;
using EvtxViewer.Models;

// Teste 1: Enumerar channels disponiveis no Windows
Console.WriteLine("=== ENUMERAR CHANNELS ===");
var reader = new EvtxReader();
var channels = reader.EnumerateChannels();
Console.WriteLine($"Total channels: {channels.Count}");
Console.WriteLine("Primeiros 10:");
foreach (var c in channels.Take(10))
    Console.WriteLine($"  {c}");

// Teste 2: Ler channel System ao vivo (limitado para o teste nao demorar)
Console.WriteLine("\n=== LER CHANNEL System AO VIVO (limite 1000) ===");
string channel = "System";
int count = 0;
DateTime first = DateTime.MaxValue, last = DateTime.MinValue;
var levels = new Dictionary<EventSeverity, int>();
var ids = new Dictionary<int, int>();

foreach (var e in reader.ReadChannel(channel, CancellationToken.None))
{
    count++;
    if (e.TimeCreated < first) first = e.TimeCreated;
    if (e.TimeCreated > last) last = e.TimeCreated;
    levels[e.Severity] = levels.GetValueOrDefault(e.Severity) + 1;
    ids[e.EventId] = ids.GetValueOrDefault(e.EventId) + 1;
    if (count >= 1000) break;
}

Console.WriteLine($"Channel '{channel}' - eventos lidos: {count} (limite 1000)");
Console.WriteLine($"Periodo: {first:yyyy-MM-dd HH:mm} ate {last:yyyy-MM-dd HH:mm}");
Console.WriteLine("Por severidade:");
foreach (var (sev, n) in levels.OrderByDescending(x => x.Key))
    Console.WriteLine($"  {sev,-12} {n}");
Console.WriteLine("Top 3 EventIDs:");
foreach (var (id, n) in ids.OrderByDescending(x => x.Value).Take(3))
    Console.WriteLine($"  ID {id,-6} {n}");
Console.WriteLine("\nSMOKE TEST READCHANNEL: OK");

