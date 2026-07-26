using System.Diagnostics;
using System.IO;
using System.Text;
using EvtxViewer.Core;
using EvtxViewer.Models;
using EvtxViewer.Storage;

namespace EvtxViewer.Services;

internal sealed class CachedEventExporter(EventCache cache)
{
    public Task<int> ExportEventsAsync(
        CacheLoad load,
        EventFilter filter,
        int minOccurrences,
        EventSort sort,
        string extension,
        string destination,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => ExportEvents(
                load,
                filter,
                minOccurrences,
                sort,
                extension,
                destination,
                cancellationToken),
            cancellationToken);

    public Task<int> ExportIdsAsync(
        CacheLoad load,
        EventFilter filter,
        int minOccurrences,
        string destination,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => ExportIds(
                load,
                filter,
                minOccurrences,
                destination,
                cancellationToken),
            cancellationToken);

    private int ExportEvents(
        CacheLoad load,
        EventFilter filter,
        int minOccurrences,
        EventSort sort,
        string extension,
        string destination,
        CancellationToken cancellationToken)
    {
        var temporary = GetTemporaryPath(destination);
        try
        {
            var total = cache.Count(
                load,
                filter,
                minOccurrences,
                cancellationToken);
            var records = cache.Enumerate(
                load,
                filter,
                minOccurrences,
                sort,
                cancellationToken);

            switch (extension)
            {
                case ".csv":
                    ExportService.ToCsv(records, temporary);
                    break;
                case ".json":
                    ExportService.ToJson(records, temporary);
                    break;
                case ".xml":
                    ExportXml(records, temporary, cancellationToken);
                    break;
                default:
                    throw new InvalidOperationException(
                        "Formato de exportacao invalido.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            return total;
        }
        finally
        {
            TryDeleteTemporaryFile(temporary);
        }
    }

    private int ExportIds(
        CacheLoad load,
        EventFilter filter,
        int minOccurrences,
        string destination,
        CancellationToken cancellationToken)
    {
        var temporary = GetTemporaryPath(destination);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var counts = cache.CountEventIds(
                load,
                filter,
                minOccurrences,
                cancellationToken);
            using (var writer = new StreamWriter(
                       temporary,
                       false,
                       new UTF8Encoding(false)))
            {
                writer.WriteLine("EventId,Quantidade");
                foreach (var (eventId, count) in counts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    writer.WriteLine($"{eventId},{count}");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            return counts.Count;
        }
        finally
        {
            TryDeleteTemporaryFile(temporary);
        }
    }

    private static void ExportXml(
        IEnumerable<EventRecord> records,
        string path,
        CancellationToken cancellationToken)
    {
        using var writer = new StreamWriter(
            path,
            false,
            new UTF8Encoding(false));
        writer.Write("<Events>");
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var body = record.Xml ?? "<Event/>";
            writer.Write(body.StartsWith("<Event", StringComparison.OrdinalIgnoreCase)
                ? body
                : "<Event>" + body + "</Event>");
        }
        writer.Write("</Events>");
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
            Trace.WriteLine(
                "Falha ao remover arquivo temporario: " + ex.Message);
        }
    }
}
