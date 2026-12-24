using EvtxSmokeTest;
using EvtxViewer.Core;

// Sem argumentos: enumera os channels (o que a arvore "Logs de Aplicativos e Servicos" faz).
// bench <arquivo.evtx|canal>     mede leitura, carga no cache e consultas.
// checksum <arquivo.evtx|canal>  imprime contagem e SHA-256 dos eventos lidos, na ordem.
if (args.Length == 2 && args[0] == "bench")
    return await LoadBenchmark.RunAsync(args[1]);
if (args.Length == 2 && args[0] == "checksum")
    return LoadBenchmark.PrintChecksum(args[1]);

Console.WriteLine("=== EnumerateChannels (Logs de Aplicativos e Servicos) ===");
var reader = new EvtxReader();
try
{
    var channels = reader.EnumerateChannels();
    Console.WriteLine($"OK: {channels.Count} channels");
    foreach (var c in channels.Take(5)) Console.WriteLine("  " + c);
    return 0;
}
catch (Exception ex)
{
    Console.WriteLine("ERRO CAPTURADO:");
    Console.WriteLine(ex.GetType().Name + ": " + ex.Message);
    Console.WriteLine(ex.ToString());
    return 1;
}
