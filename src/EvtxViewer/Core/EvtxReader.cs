using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using EvtxViewer.Core.Native;
using EvtxViewer.Models;

namespace EvtxViewer.Core;

/// <summary>
/// Le arquivos .evtx via wevtapi.dll. Leitura paginada (streaming) para
/// nao estourar memoria com arquivos enormes. Lancavel em Task.Run.
/// </summary>
/// <param name="warn">
/// Recebe uma linha, na thread da leitura, quando ela chega ao fim com registros ignorados.
/// </param>
public sealed class EvtxReader(Action<string>? warn = null)
{
    private const uint BatchSize = 256;
    private const uint ReadTimeoutMilliseconds = 1000;

    /// <summary>
    /// Le eventos de um arquivo .evtx. Streaming/paginado. Lancavel em Task.Run.
    /// </summary>
    public IEnumerable<EventRecord> Read(string evtxPath, CancellationToken ct)
        => ReadSource(evtxPath, isFile: true, ct);

    /// <summary>
    /// Le eventos de um channel ao vivo (System, Application, Security, etc).
    /// Le o que esta registrado no momento, na direcao cronologica.
    /// </summary>
    public IEnumerable<EventRecord> ReadChannel(string channelName, CancellationToken ct)
        => ReadSource(channelName, isFile: false, ct);

    private IEnumerable<EventRecord> ReadSource(string pathOrChannel, bool isFile, CancellationToken ct)
    {
        if (isFile && !File.Exists(pathOrChannel))
            throw new FileNotFoundException("Arquivo .evtx nao encontrado.", pathOrChannel);

        var flags = (isFile ? NativeWevtapi.EvtQueryFilePath : NativeWevtapi.EvtQueryChannelPath)
                  | NativeWevtapi.EvtQueryForwardDirection;

        var query = NativeWevtapi.EvtQuery(IntPtr.Zero, pathOrChannel, "*", flags);
        if (query == IntPtr.Zero || query == new IntPtr(-1))
        {
            var openError = Marshal.GetLastWin32Error();
            throw new EvtxReadException(
                $"Falha ao abrir {(isFile ? "arquivo" : "channel")}. {new Win32Exception(openError).Message}: {pathOrChannel}",
                openError);
        }

        try
        {
            var buffer = new IntPtr[BatchSize];
            var records = new EventRecord?[BatchSize];
            using var publisherMetadata = new PublisherMetadataPool();
            var decodeOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(
                    Environment.ProcessorCount - ReservedProcessors, 1, MaxDecodeWorkers),
                CancellationToken = ct,
            };
            var skipped = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Array.Clear(buffer);
                if (!NativeWevtapi.EvtNext(
                        query, BatchSize, buffer, ReadTimeoutMilliseconds, 0, out uint returned))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == NativeWevtapi.ErrorNoMoreItems)
                    {
                        if (skipped > 0)
                            warn?.Invoke($"AVISO: {skipped} registro(s) ignorado(s): XML do evento ilegivel.");
                        yield break;
                    }
                    if (err == NativeWevtapi.ErrorTimeout)
                        continue;
                    throw new EvtxReadException(
                        $"EvtNext falhou (erro {err}): {new Win32Exception(err).Message}",
                        err);
                }

                try
                {
                    var count = checked((int)returned);
                    DecodeBatch(buffer, records, count, publisherMetadata, decodeOptions);
                    for (var i = 0; i < count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var record = records[i];
                        if (record is null)
                            skipped++;
                        else
                            yield return record;
                    }
                }
                finally
                {
                    Array.Clear(records);
                    for (var i = 0; i < returned; i++)
                    {
                        if (buffer[i] == IntPtr.Zero)
                            continue;
                        NativeWevtapi.EvtClose(buffer[i]);
                        buffer[i] = IntPtr.Zero;
                    }
                }
            }
        }
        finally
        {
            NativeWevtapi.EvtClose(query);
        }
    }

    // Um processador fica livre para a escrita no cache e para a tela.
    private const int ReservedProcessors = 1;
    private const int MaxDecodeWorkers = 8;

    /// <summary>
    /// Decodifica o lote em paralelo: EvtFormatMessage e o custo da leitura (cerca de 90% no
    /// perfil medido). O resultado entra pelo indice, o que mantem a ordem do arquivo. So a
    /// thread do leitor chama EvtNext e fecha os handles de evento.
    /// </summary>
    private static void DecodeBatch(
        IntPtr[] handles,
        EventRecord?[] records,
        int count,
        PublisherMetadataPool publisherMetadata,
        ParallelOptions options)
    {
        try
        {
            Parallel.For(0, count, options, i =>
            {
                try
                {
                    records[i] = BuildRecord(handles[i], publisherMetadata);
                }
                catch (EvtxRecordException ex)
                {
                    Trace.WriteLine("Registro EVTX ignorado: " + ex.Message);
                }
            });
        }
        catch (AggregateException ex)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(ex.Flatten().InnerExceptions[0]).Throw();
        }
    }

    /// <summary>
    /// Handles de metadata por provider, vivos a leitura inteira e divididos entre os
    /// trabalhadores. Um handle serve um trabalhador por vez (a API nao documenta uso concorrente
    /// do mesmo handle); so se abre outro handle do mesmo provider quando todos os abertos estao
    /// em uso. Abrir metadata e caro e nao escala entre threads: com um cache por trabalhador,
    /// cada provider era aberto uma vez por trabalhador.
    /// </summary>
    private sealed class PublisherMetadataPool : IDisposable
    {
        // Limite de handles abertos; ao chegar nele, os ociosos sao fechados e reabertos sob demanda.
        private const int MaxOpenHandles = 512;

        private readonly ConcurrentDictionary<string, ProviderHandles> _providers =
            new(StringComparer.OrdinalIgnoreCase);
        private int _open;

        /// <summary>Devolve IntPtr.Zero quando o provider nao tem metadata nesta maquina.</summary>
        public IntPtr Rent(string provider)
        {
            var handles = _providers.GetOrAdd(provider, static _ => new ProviderHandles());
            if (handles.Idle.TryPop(out var handle))
                return handle;
            if (handles.Unavailable)
                return IntPtr.Zero;
            if (Volatile.Read(ref _open) >= MaxOpenHandles)
                CloseIdle();

            handle = NativeWevtapi.EvtOpenPublisherMetadata(IntPtr.Zero, provider, null, 0, 0);
            if (handle == IntPtr.Zero)
                handles.Unavailable = true;
            else
                Interlocked.Increment(ref _open);
            return handle;
        }

        public void Return(string provider, IntPtr handle)
        {
            if (_providers.TryGetValue(provider, out var handles))
                handles.Idle.Push(handle);
        }

        public void Dispose() => CloseIdle();

        private void CloseIdle()
        {
            foreach (var handles in _providers.Values)
            {
                while (handles.Idle.TryPop(out var handle))
                {
                    NativeWevtapi.EvtClose(handle);
                    Interlocked.Decrement(ref _open);
                }
            }
        }

        private sealed class ProviderHandles
        {
            public ConcurrentStack<IntPtr> Idle { get; } = new();

            public volatile bool Unavailable;
        }
    }

    /// <summary>Lista todos os channels de log disponiveis no Windows local.</summary>
    public IReadOnlyList<string> EnumerateChannels()
    {
        var result = new List<string>(256);
        var enumHandle = NativeWevtapi.EvtOpenChannelEnum(IntPtr.Zero, 0);
        if (enumHandle == IntPtr.Zero)
            throw NativeWevtapi.LastError();

        try
        {
            var capacity = 1024u;
            var ptr = Marshal.AllocHGlobal(checked((int)capacity * sizeof(char)));
            try
            {
                while (true)
                {
                    var ok = NativeWevtapi.EvtNextChannelPath(
                        enumHandle, capacity, ptr, out var used);
                    var error = Marshal.GetLastWin32Error();

                    if (!ok)
                    {
                        if (error == NativeWevtapi.ErrorNoMoreItems)
                            break;
                        if (error == NativeWevtapi.ErrorInsufficientBuffer && used > capacity)
                        {
                            capacity = used;
                            ptr = Marshal.ReAllocHGlobal(
                                ptr, checked((nint)((long)capacity * sizeof(char))));
                            continue;
                        }
                        throw new EvtxReadException(
                            $"EvtNextChannelPath falhou: {new Win32Exception(error).Message}",
                            error);
                    }

                    var length = checked((int)used) - 1;
                    if (length > 0)
                        result.Add(Marshal.PtrToStringUni(ptr, length) ?? string.Empty);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
            return result;
        }
        finally
        {
            NativeWevtapi.EvtClose(enumHandle);
        }
    }

    private static EventRecord BuildRecord(
        IntPtr eventHandle,
        PublisherMetadataPool publisherMetadata)
    {
        string? xml;
        try
        {
            xml = RenderString(eventHandle, NativeWevtapi.EvtRenderEventXml);
        }
        catch (Win32Exception ex)
        {
            throw new EvtxRecordException("Falha ao renderizar XML do evento.", ex);
        }
        if (string.IsNullOrEmpty(xml))
            throw new EvtxRecordException("Render XML retornou vazio.");

        // Parse defensivo: evento corrompido vira EvtxRecordException (tratado acima).
        EventXmlParser.Parsed parsed;
        try { parsed = EventXmlParser.Parse(xml); }
        catch (Exception ex) { throw new EvtxRecordException("XML invalido: " + ex.Message, ex); }
        var levelDisplayName = string.IsNullOrEmpty(parsed.LevelDisplayName)
            ? EventLevel.DisplayName(parsed.Level)
            : parsed.LevelDisplayName;

        return new EventRecord
        {
            RecordId = parsed.RecordId,
            TimeCreated = parsed.TimeCreated,
            EventId = parsed.EventId,
            Qualifiers = parsed.Qualifiers,
            ProviderName = parsed.ProviderName,
            ProviderGuid = parsed.ProviderGuid,
            LogName = parsed.LogName,
            MachineName = parsed.MachineName,
            UserName = parsed.SecurityUserId,
            Level = parsed.Level,
            LevelDisplayName = levelDisplayName,
            Opcode = parsed.Opcode,
            Task = parsed.Task,
            OpcodeDisplayName = parsed.OpcodeDisplayName,
            TaskDisplayName = parsed.TaskDisplayName,
            Xml = xml,
            Message = TryFormatMessage(eventHandle, parsed.ProviderName, publisherMetadata)
        };
    }

    // Cabe o XML e a mensagem da grande maioria dos eventos; o buffer cresce quando a API pede mais.
    private const int InitialTextBufferChars = 8192;

    // EvtRender mede o buffer em bytes; EvtFormatMessage, em caracteres.
    private const uint BytesPerChar = sizeof(char);

    // Um buffer por thread, reaproveitado entre eventos: uma chamada nativa por texto em vez de
    // sonda de tamanho + leitura. RenderString e TryFormatMessage copiam para string antes de voltar.
    [ThreadStatic]
    private static char[]? t_textBuffer;

    private static char[] TextBuffer => t_textBuffer ??= new char[InitialTextBufferChars];

    private static char[] GrowTextBuffer(uint neededChars) =>
        t_textBuffer = new char[checked((int)neededChars)];

    private static string? RenderString(IntPtr fragment, uint flags)
    {
        var buffer = TextBuffer;
        if (!RenderInto(fragment, flags, buffer, out var usedBytes))
        {
            int err = Marshal.GetLastWin32Error();
            if (err != (int)NativeWevtapi.ErrorInsufficientBuffer || usedBytes == 0)
                throw new Win32Exception(err);
            buffer = GrowTextBuffer(usedBytes / BytesPerChar + 1);
            if (!RenderInto(fragment, flags, buffer, out usedBytes))
                throw NativeWevtapi.LastError();
        }

        if (usedBytes == 0)
            return null;
        // wevtapi render Unicode: (bytes / 2) - 1 chars (sem o null terminator).
        int charCount = checked((int)(usedBytes / BytesPerChar)) - 1;
        return charCount <= 0 ? string.Empty : new string(buffer, 0, charCount);
    }

    private static bool RenderInto(IntPtr fragment, uint flags, char[] buffer, out uint usedBytes) =>
        NativeWevtapi.EvtRender(
            IntPtr.Zero, fragment, flags, checked((uint)buffer.Length * BytesPerChar), buffer,
            out usedBytes, out _);

    private static string? TryFormatMessage(
        IntPtr eventHandle,
        string provider,
        PublisherMetadataPool publisherMetadata)
    {
        if (string.IsNullOrEmpty(provider))
            return null;
        try
        {
            var metadataHandle = publisherMetadata.Rent(provider);
            if (metadataHandle == IntPtr.Zero)
                return null;

            try
            {
                var buffer = TextBuffer;
                if (!FormatInto(metadataHandle, eventHandle, buffer, out var usedChars))
                    return null;
                if (usedChars > buffer.Length)
                {
                    buffer = GrowTextBuffer(usedChars);
                    if (!FormatInto(metadataHandle, eventHandle, buffer, out usedChars)
                        || usedChars > buffer.Length)
                        return null;
                }

                var length = checked((int)usedChars) - 1;
                return length <= 0 ? null : new string(buffer, 0, length);
            }
            finally
            {
                publisherMetadata.Return(provider, metadataHandle);
            }
        }
        catch (Exception ex)
        {
            // Publisher metadata pode nao estar disponivel (log exportado de outra maquina).
            Trace.WriteLine("Mensagem do provider indisponivel: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Verdadeiro quando a API entregou o texto ou o tamanho dele em usedChars: sucesso, buffer
    /// pequeno (usedChars maior que o buffer) ou marcador sem valor no modelo da mensagem. Nesse
    /// ultimo caso a API acusa erro, mas escreve o texto com o marcador no lugar.
    /// </summary>
    private static bool FormatInto(
        IntPtr metadataHandle, IntPtr eventHandle, char[] buffer, out uint usedChars) =>
        NativeWevtapi.EvtFormatMessage(
            metadataHandle, eventHandle, 0, 0, IntPtr.Zero,
            NativeWevtapi.EvtFormatMessageEvent, (uint)buffer.Length, buffer, out usedChars)
        || Marshal.GetLastWin32Error() is (int)NativeWevtapi.ErrorInsufficientBuffer
            or NativeWevtapi.ErrorEvtUnresolvedValueInsert
            or NativeWevtapi.ErrorEvtUnresolvedParameterInsert
            or NativeWevtapi.ErrorEvtMaxInsertsReached;
}

public sealed class EvtxReadException(string message, int errorCode = 0) : Exception(message)
{
    private const int ErrorAccessDenied = 5;

    /// <summary>Codigo Win32 da falha nativa; 0 quando a falha nao veio de uma chamada nativa.</summary>
    public int ErrorCode { get; } = errorCode;

    /// <summary>O texto da mensagem muda com o idioma do Windows; o codigo nao.</summary>
    public bool IsAccessDenied => ErrorCode == ErrorAccessDenied;
}
public sealed class EvtxRecordException : Exception
{
    public EvtxRecordException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
