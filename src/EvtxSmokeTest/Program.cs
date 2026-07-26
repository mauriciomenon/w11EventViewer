using EvtxViewer.Core;
// Reproduz: enumerar channels (o que LoadAppServiceLogs faz ao expandir o no)
Console.WriteLine("=== EnumerateChannels (Logs de Aplicativos e Servicos) ===");
var reader = new EvtxReader();
try {
    var channels = reader.EnumerateChannels();
    Console.WriteLine($"OK: {channels.Count} channels");
    foreach (var c in channels.Take(5)) Console.WriteLine("  " + c);
} catch (Exception ex) {
    Console.WriteLine("ERRO CAPTURADO:");
    Console.WriteLine(ex.GetType().Name + ": " + ex.Message);
    Console.WriteLine(ex.ToString());
    Environment.ExitCode = 1;
}
