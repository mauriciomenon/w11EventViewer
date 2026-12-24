using System.Diagnostics;
using System.IO;

namespace EvtxViewer.Services;

/// <summary>
/// Arquivo de exportacao escrito ao lado do destino e trocado por ele so no fim: o destino nunca
/// fica pela metade. Dispose remove o temporario que nao chegou a ser publicado.
/// </summary>
internal sealed class TemporaryExportFile(string destination) : IDisposable
{
    public string Path { get; } = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";

    /// <summary>Troca o destino pelo temporario numa operacao so (mesmo volume).</summary>
    public void Publish() => File.Move(Path, destination, overwrite: true);

    public void Dispose()
    {
        try
        {
            if (File.Exists(Path))
                File.Delete(Path);
        }
        catch (Exception ex)
        {
            Trace.WriteLine("Falha ao remover arquivo temporario: " + ex.Message);
        }
    }
}
