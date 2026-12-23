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
        EventQuerySpec query,
        EventSort sort,
        string extension,
        string destination,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => ExportEvents(
                load,
                query,
                sort,
                extension,
                destination,
                cancellationToken),
            cancellationToken);

    public Task<int> ExportIdsAsync(
        CacheLoad load,
        EventQuerySpec query,
        string destination,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => ExportIds(
                load,
                query,
                destination,
                cancellationToken),
            cancellationToken);

    private int ExportEvents(
        CacheLoad load,
        EventQuerySpec query,
        EventSort sort,
        string extension,
        string destination,
        CancellationToken cancellationToken)
    {
        var output = new TemporaryExportFile(destination);
        var temporary = output.Path;
        try
        {
            var total = cache.Count(
                load,
                query,
                cancellationToken);
            var records = cache.Enumerate(
                load,
                query,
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
            output.Publish();
            return total;
        }
        finally
        {
            output.Dispose();
        }
    }

    private int ExportIds(
        CacheLoad load,
        EventQuerySpec query,
        string destination,
        CancellationToken cancellationToken)
    {
        var output = new TemporaryExportFile(destination);
        var temporary = output.Path;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var counts = cache.CountEventIds(
                load,
                query,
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
            output.Publish();
            return counts.Count;
        }
        finally
        {
            output.Dispose();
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
}
