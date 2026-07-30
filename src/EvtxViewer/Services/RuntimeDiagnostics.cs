using System.IO;
using System.Text;

namespace EvtxViewer.Services;

internal static class RuntimeDiagnostics
{
    private static readonly object Sync = new();

    public static void Write(string operation, Exception exception, string? sourceDisplay)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "smin_event_viewer");
            Directory.CreateDirectory(directory);
            var entry = new StringBuilder()
                .AppendLine($"[{DateTime.UtcNow:O}] {operation}")
                .AppendLine("Fonte: " + (sourceDisplay ?? "nao informada"))
                .AppendLine(exception.ToString())
                .AppendLine();
            lock (Sync)
                File.AppendAllText(Path.Combine(directory, "runtime-errors.log"), entry.ToString());
        }
        catch (Exception writeException)
        {
            System.Diagnostics.Trace.WriteLine("Falha ao gravar diagnostico: " + writeException);
        }
    }
}
