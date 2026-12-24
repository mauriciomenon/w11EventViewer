using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EvtxViewer.Core;
using EvtxViewer.Core.Native;
using EvtxViewer.Models;
using EvtxViewer.Services;
using EvtxViewer.Storage;

namespace EvtxSmokeTest;

/// <summary>Mede o caminho real de carga e consulta, sem interface grafica.</summary>
internal static class LoadBenchmark
{
    private const int PageSize = 300;
    private const string SearchTerm = "error";

    public static async Task<int> RunAsync(string source)
    {
        var producer = CreateProducer(source);
        MeasureNativeEnumeration(source);

        var watch = Stopwatch.StartNew();
        var read = 0;
        foreach (var _ in producer(CancellationToken.None))
            read++;
        Report("leitura", read, watch.Elapsed);

        var directory = Path.Combine(Path.GetTempPath(), "w11EventViewer-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var cachePath = Path.Combine(directory, "bench.sqlite");
        try
        {
            using (var cache = new EventCache(cachePath))
            {
                var loader = new EventLoadService(cache, Console.WriteLine);
                watch.Restart();
                var result = await loader.LoadAsync(
                    producer,
                    "bench:" + source,
                    "bench",
                    Task.CompletedTask,
                    _ => Task.CompletedTask,
                    _ => Task.CompletedTask,
                    CancellationToken.None);
                Report("carga", result.Count, watch.Elapsed);
                Console.WriteLine($"cache;{new FileInfo(cachePath).Length / (1024d * 1024d):F1} MiB");

                var queries = new EventQueryService(cache);
                var everything = new EventQuerySpec(new EventFilter(), 0, [], string.Empty);
                watch.Restart();
                var page = await queries.QueryAsync(
                    result.Load, everything, new EventSort(), null, true, PageSize, CancellationToken.None);
                Report("consulta sem filtro", page.MatchedCount, watch.Elapsed);

                var search = new EventQuerySpec(
                    new EventFilter { SearchText = SearchTerm }, 0, [], string.Empty);
                watch.Restart();
                page = await queries.QueryAsync(
                    result.Load, search, new EventSort(), null, true, PageSize, CancellationToken.None);
                Report($"busca \"{SearchTerm}\"", page.MatchedCount, watch.Elapsed);

                watch.Restart();
                var analysis = await new EventAnalysisService(cache).AnalyzeAsync(
                    result.Load, everything, AnalysisScope.FullLoad, CancellationToken.None);
                Report("analise", analysis.ScopedCount, watch.Elapsed);
            }
            return 0;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Piso da leitura: so EvtNext e EvtClose, sem EvtRender, XML nem mensagem. Essa parte roda
    /// numa thread so; a diferenca para "leitura" e o que a decodificacao paralela ainda custa.
    /// </summary>
    private static void MeasureNativeEnumeration(string source)
    {
        const int batchSize = 256;
        const uint timeoutMilliseconds = 1000;
        var flags = (File.Exists(source) ? NativeWevtapi.EvtQueryFilePath : NativeWevtapi.EvtQueryChannelPath)
                  | NativeWevtapi.EvtQueryForwardDirection;
        var watch = Stopwatch.StartNew();
        var query = NativeWevtapi.EvtQuery(IntPtr.Zero, source, "*", flags);
        if (query == IntPtr.Zero)
        {
            Console.WriteLine("enumeracao nativa;falhou ao abrir");
            return;
        }

        var handles = new IntPtr[batchSize];
        var total = 0;
        try
        {
            while (NativeWevtapi.EvtNext(query, batchSize, handles, timeoutMilliseconds, 0, out var returned))
            {
                for (var i = 0; i < returned; i++)
                    NativeWevtapi.EvtClose(handles[i]);
                total += (int)returned;
            }
        }
        finally
        {
            NativeWevtapi.EvtClose(query);
        }
        Report("enumeracao nativa", total, watch.Elapsed);
    }

    public static int PrintChecksum(string source)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var count = 0;
        var withoutMessage = 0;
        foreach (var record in CreateProducer(source)(CancellationToken.None))
        {
            count++;
            if (record.Message is null)
                withoutMessage++;
            hash.AppendData(Encoding.UTF8.GetBytes(string.Join(
                '\u001F',
                record.RecordId.ToString(CultureInfo.InvariantCulture),
                record.TimeCreated.Ticks.ToString(CultureInfo.InvariantCulture),
                record.EventId.ToString(CultureInfo.InvariantCulture),
                record.Qualifiers?.ToString(CultureInfo.InvariantCulture),
                record.Level.ToString(CultureInfo.InvariantCulture),
                record.LevelDisplayName,
                record.ProviderName,
                record.ProviderGuid,
                record.LogName,
                record.MachineName,
                record.UserName,
                record.Opcode?.ToString(CultureInfo.InvariantCulture),
                record.Task?.ToString(CultureInfo.InvariantCulture),
                record.Message,
                record.Xml)));
        }
        Console.WriteLine($"eventos;{count}");
        Console.WriteLine($"sem mensagem;{withoutMessage}");
        Console.WriteLine("sha256;" + Convert.ToHexString(hash.GetHashAndReset()));
        return 0;
    }

    private static Func<CancellationToken, IEnumerable<EventRecord>> CreateProducer(string source)
    {
        var reader = new EvtxReader(Console.WriteLine);
        return File.Exists(source)
            ? token => reader.Read(source, token)
            : token => reader.ReadChannel(source, token);
    }

    private static void Report(string stage, int events, TimeSpan elapsed) =>
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{stage};{events} eventos;{elapsed.TotalSeconds:F2} s;{events / Math.Max(elapsed.TotalSeconds, 0.001):F0} eventos/s"));
}
