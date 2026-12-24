using EvtxViewer.Core;
using EvtxViewer.Models;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>
/// O leitor decodifica cada lote em paralelo. Aqui ele le o canal Application desta maquina,
/// que existe em todo Windows: a ordem tem de ser a do canal e duas leituras tem de dar o mesmo
/// conteudo. A comparacao campo a campo com um arquivo de referencia fica no modo checksum do
/// EvtxSmokeTest, porque um .evtx real carrega dados da maquina e nao entra no repositorio.
/// </summary>
public sealed class EvtxReaderTests
{
    private const string Channel = "Application";

    // Varios lotes de 256 do leitor: cobre a decodificacao paralela e a emenda entre lotes.
    private const int SampleSize = 1500;

    [Fact]
    public void ReadChannel_KeepsChannelOrder_AndReadsTheSameContentTwice()
    {
        var first = ReadSample();
        var second = ReadSample();

        Assert.NotEmpty(first);
        Assert.Equal(first.OrderBy(record => record.RecordId), first);
        Assert.Equal(first.Count, first.Select(record => record.RecordId).Distinct().Count());

        // O canal e vivo: o registro mais antigo pode sair entre as duas leituras.
        var secondById = second.ToDictionary(record => record.RecordId);
        var common = first.Where(record => secondById.ContainsKey(record.RecordId)).ToArray();
        Assert.NotEmpty(common);
        Assert.All(
            common,
            record => Assert.Equal(Fingerprint(record), Fingerprint(secondById[record.RecordId])));
    }

    [Fact]
    public void ReadChannel_Cancellation_StopsTheEnumeration()
    {
        using var cancellation = new CancellationTokenSource();
        var read = 0;

        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            foreach (var _ in new EvtxReader().ReadChannel(Channel, cancellation.Token))
            {
                if (++read == 10)
                    cancellation.Cancel();
            }
        });
    }

    [Fact]
    public void Read_MissingFile_ThrowsFileNotFound()
    {
        var reader = new EvtxReader();

        Assert.Throws<FileNotFoundException>(
            () => reader.Read(@"Z:\nao-existe\arquivo.evtx", CancellationToken.None).Any());
    }

    private static List<EventRecord> ReadSample() =>
        new EvtxReader().ReadChannel(Channel, CancellationToken.None).Take(SampleSize).ToList();

    private static string Fingerprint(EventRecord record) => string.Join(
        '\u001F',
        record.TimeCreated.Ticks,
        record.EventId,
        record.Level,
        record.ProviderName,
        record.LogName,
        record.MachineName,
        record.Message,
        record.Xml);
}
