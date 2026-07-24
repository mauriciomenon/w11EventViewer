using EvtxViewer.Core;
using EvtxViewer.Models;

var path = args.Length > 0 ? args[0] : @"C:\Users\mauri\gitlab\smin_event_viewer\test_data\sample_system.evtx";

Console.WriteLine($"Lendo: {path}");
var reader = new EvtxReader();
int count = 0;
DateTime first = DateTime.MaxValue, last = DateTime.MinValue;
var providers = new HashSet<string>();
var levels = new Dictionary<EventSeverity, int>();
var ids = new Dictionary<int, int>();

foreach (var e in reader.Read(path, CancellationToken.None))
{
    count++;
    if (e.TimeCreated < first) first = e.TimeCreated;
    if (e.TimeCreated > last) last = e.TimeCreated;
    providers.Add(e.ProviderName);
    levels[e.Severity] = levels.GetValueOrDefault(e.Severity) + 1;
    ids[e.EventId] = ids.GetValueOrDefault(e.EventId) + 1;
}

Console.WriteLine($"Total eventos lidos: {count}");
Console.WriteLine($"Providers unicos: {providers.Count}");
Console.WriteLine($"Periodo: {first:yyyy-MM-dd HH:mm} ate {last:yyyy-MM-dd HH:mm}");
Console.WriteLine("Por severidade:");
foreach (var (sev, n) in levels.OrderByDescending(x => x.Key))
    Console.WriteLine($"  {sev,-12} {n}");
Console.WriteLine("Top 5 EventIDs:");
foreach (var (id, n) in ids.OrderByDescending(x => x.Value).Take(5))
    Console.WriteLine($"  ID {id,-6} {n}");
Console.WriteLine("Amostra (primeiro evento):");
var sample = reader.Read(path, CancellationToken.None).First();
Console.WriteLine($"  Provider: {sample.ProviderName}");
Console.WriteLine($"  ID: {sample.EventId} ({sample.LevelDisplayName})");
Console.WriteLine($"  Mensagem: {(sample.Message ?? "(null)").Replace("\n", " ").Replace("\r", "")[..Math.Min(120, (sample.Message ?? "").Length)]}");
Console.WriteLine("\nSMOKE TEST: OK");
