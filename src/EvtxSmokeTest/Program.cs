using EvtxViewer.Core;
using EvtxViewer.Models;

// Teste: ler os .evtx que o usuario reportou como "nao abriram"
var reader = new EvtxReader();
string[] files = [@"C:\Users\mauri\Downloads\1.evtx", @"C:\Users\mauri\Downloads\2.evtx"];

foreach (var path in files)
{
    Console.WriteLine($"\n=== LENDO: {path} ===");
    try
    {
        int count = 0;
        foreach (var e in reader.Read(path, CancellationToken.None))
        {
            if (count == 0)
            {
                Console.WriteLine($"  Primeiro evento OK:");
                Console.WriteLine($"    Provider: {e.ProviderName}");
                Console.WriteLine($"    ID: {e.EventId} ({e.LevelDisplayName})");
                Console.WriteLine($"    Hora: {e.TimeCreated}");
            }
            count++;
        }
        Console.WriteLine($"  TOTAL: {count} eventos lidos.");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  ERRO: {ex.GetType().Name}: {ex.Message}");
        Console.WriteLine($"  Stack: {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
    }
}


