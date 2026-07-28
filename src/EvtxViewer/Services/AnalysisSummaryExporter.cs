using System.IO;
using System.IO.Compression;
using System.Text;
using EvtxViewer.Core;

namespace EvtxViewer.Services;

internal sealed record AnalysisExportCount(string Label, int Count);

internal sealed record AnalysisExportSnapshot(
    DateTimeOffset CreatedAt,
    string Scope,
    string ManualFilter,
    string AnalysisSelection,
    int TotalCount,
    int ScopedCount,
    IReadOnlyList<AnalysisExportCount> EventIds,
    IReadOnlyList<AnalysisExportCount> Providers,
    IReadOnlyList<AnalysisExportCount> Hours,
    IReadOnlyList<AnalysisExportCount> Categories)
{
    public static AnalysisExportSnapshot Create(
        AnalysisScope scope,
        EventQuerySpec query,
        EventAnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(result);
        return new AnalysisExportSnapshot(
            DateTimeOffset.UtcNow,
            scope == AnalysisScope.FullLoad ? "Carga completa" : "Filtro atual",
            query.ManualFilter.Description(),
            query.AnalysisLabel,
            result.TotalCount,
            result.ScopedCount,
            Copy(result.EventIds),
            Copy(result.Providers),
            Copy(result.Hours),
            Copy(result.Categories));
    }

    private static IReadOnlyList<AnalysisExportCount> Copy(IReadOnlyList<AnalysisCount> source) =>
        Array.AsReadOnly(source.Select(item => new AnalysisExportCount(
            item.DisplayName,
            item.Count)).ToArray());
}

internal sealed class AnalysisSummaryExporter
{
    public Task<int> ExportAsync(
        AnalysisExportSnapshot snapshot,
        string destination,
        CancellationToken cancellationToken) => Task.Run(
            () => Export(snapshot, destination, cancellationToken),
            cancellationToken);

    private static int Export(
        AnalysisExportSnapshot snapshot,
        string destination,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var temporary = GetTemporaryPath(destination);
        try
        {
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                WriteSummary(archive, snapshot, cancellationToken);
                WriteCounts(archive, "EventosPorId.csv", "EventId", snapshot.EventIds, cancellationToken);
                WriteCounts(archive, "EventosPorProvider.csv", "Provider", snapshot.Providers, cancellationToken);
                WriteCounts(archive, "EventosPorHora.csv", "Hora", snapshot.Hours, cancellationToken);
                WriteCounts(archive, "EventosPorCategoria.csv", "Categoria", snapshot.Categories, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            ReplaceAtomically(temporary, destination);
            return snapshot.ScopedCount;
        }
        finally
        {
            TryDeleteTemporaryFile(temporary);
        }
    }

    private static void WriteSummary(
        ZipArchive archive,
        AnalysisExportSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        WriteRows(
            archive,
            "Resumo.csv",
            ["Campo", "Valor"],
            [
                ["GeradoEmUtc", snapshot.CreatedAt.ToString("O")],
                ["Escopo", snapshot.Scope],
                ["FiltroManual", snapshot.ManualFilter],
                ["SelecaoAnalise", snapshot.AnalysisSelection],
                ["TotalCarga", snapshot.TotalCount.ToString(System.Globalization.CultureInfo.InvariantCulture)],
                ["TotalEscopo", snapshot.ScopedCount.ToString(System.Globalization.CultureInfo.InvariantCulture)]
            ],
            cancellationToken);
    }

    private static void WriteCounts(
        ZipArchive archive,
        string entryName,
        string label,
        IReadOnlyList<AnalysisExportCount> counts,
        CancellationToken cancellationToken) => WriteRows(
            archive,
            entryName,
            [label, "Quantidade"],
            counts.Select(item => new[]
            {
                item.Label,
                item.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }),
            cancellationToken);

    private static void WriteRows(
        ZipArchive archive,
        string entryName,
        IReadOnlyList<string> header,
        IEnumerable<IReadOnlyList<string>> rows,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        WriteRow(writer, header);
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteRow(writer, row);
        }
    }

    private static void WriteRow(TextWriter writer, IEnumerable<string> values) =>
        writer.WriteLine(string.Join(",", values.Select(ExportService.EscapeCsvField)));

    private static void ReplaceAtomically(string temporary, string destination)
    {
        if (File.Exists(destination))
        {
            File.Replace(temporary, destination, destinationBackupFileName: null);
            return;
        }
        File.Move(temporary, destination);
    }

    private static string GetTemporaryPath(string destination) =>
        destination + "." + Guid.NewGuid().ToString("N") + ".tmp";

    private static void TryDeleteTemporaryFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(
                "Falha ao remover temporario da analise: " + ex.Message);
        }
    }
}
