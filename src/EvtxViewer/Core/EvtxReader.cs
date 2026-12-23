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
public sealed class EvtxReader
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
            using var publisherMetadata = new PublisherMetadataCache();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Array.Clear(buffer);
                if (!NativeWevtapi.EvtNext(
                        query, BatchSize, buffer, ReadTimeoutMilliseconds, 0, out uint returned))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == NativeWevtapi.ErrorNoMoreItems)
                        yield break;
                    if (err == NativeWevtapi.ErrorTimeout)
                        continue;
                    throw new EvtxReadException(
                        $"EvtNext falhou (erro {err}): {new Win32Exception(err).Message}",
                        err);
                }

                try
                {
                    for (var i = 0; i < returned; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var eventHandle = buffer[i];
                        buffer[i] = IntPtr.Zero;
                        EventRecord? record = null;
                        try
                        {
                            record = BuildRecord(eventHandle, publisherMetadata);
                        }
                        catch (EvtxRecordException ex)
                        {
                            Trace.WriteLine("Registro EVTX ignorado: " + ex.Message);
                        }
                        finally
                        {
                            if (eventHandle != IntPtr.Zero)
                                NativeWevtapi.EvtClose(eventHandle);
                        }
                        if (record is not null)
                            yield return record;
                    }
                }
                finally
                {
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
        PublisherMetadataCache publisherMetadata)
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

    private static string? RenderString(IntPtr fragment, uint flags)
    {
        NativeWevtapi.EvtRender(IntPtr.Zero, fragment, flags, 0, IntPtr.Zero, out uint needed, out _);
        int err = Marshal.GetLastWin32Error();
        if (needed == 0)
            return err == 0 ? null : throw new Win32Exception(err);

        var ptr = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!NativeWevtapi.EvtRender(IntPtr.Zero, fragment, flags, needed, ptr,
                    out _, out _))
                throw NativeWevtapi.LastError();

            // wevtapi render Unicode: (needed / 2) - 1 chars (sem o null terminator).
            int charCount = (int)(needed / 2) - 1;
            if (charCount <= 0)
                return string.Empty;
            var chars = new char[charCount];
            Marshal.Copy(ptr, chars, 0, charCount);
            return new string(chars);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static string? TryFormatMessage(
        IntPtr eventHandle,
        string provider,
        PublisherMetadataCache publisherMetadata)
    {
        if (string.IsNullOrEmpty(provider))
            return null;
        try
        {
            var metadataHandle = publisherMetadata.Get(provider);
            if (metadataHandle == IntPtr.Zero)
                return null;

            NativeWevtapi.EvtFormatMessage(metadataHandle, eventHandle, 0, 0, IntPtr.Zero,
                NativeWevtapi.EvtFormatMessageEvent, 0, null, out uint needed);
            if (needed == 0)
                return null;
            var buffer = new char[needed];
            if (NativeWevtapi.EvtFormatMessage(
                    metadataHandle, eventHandle, 0, 0, IntPtr.Zero,
                    NativeWevtapi.EvtFormatMessageEvent,
                    (uint)buffer.Length, buffer, out _))
            {
                var length = checked((int)needed) - 1;
                return length <= 0 ? null : new string(buffer, 0, length);
            }
            return null;
        }
        catch (Exception ex)
        {
            // Publisher metadata pode nao estar disponivel (log exportado de outra maquina).
            Trace.WriteLine("Mensagem do provider indisponivel: " + ex.Message);
            return null;
        }
    }

    private sealed class PublisherMetadataCache : IDisposable
    {
        private const int Capacity = 128;
        private readonly Dictionary<string, CacheEntry> _entries =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> _usage = [];

        public IntPtr Get(string provider)
        {
            if (_entries.TryGetValue(provider, out var existing))
            {
                _usage.Remove(existing.Node);
                _usage.AddLast(existing.Node);
                return existing.Handle;
            }

            if (_entries.Count >= Capacity)
                RemoveLeastRecentlyUsed();

            var handle = NativeWevtapi.EvtOpenPublisherMetadata(
                IntPtr.Zero, provider, null, 0, 0);
            var node = _usage.AddLast(provider);
            _entries.Add(provider, new CacheEntry(handle, node));
            return handle;
        }

        public void Dispose()
        {
            foreach (var entry in _entries.Values)
            {
                if (entry.Handle != IntPtr.Zero)
                    NativeWevtapi.EvtClose(entry.Handle);
            }
            _entries.Clear();
            _usage.Clear();
        }

        private void RemoveLeastRecentlyUsed()
        {
            var node = _usage.First;
            if (node is null)
                return;

            _usage.RemoveFirst();
            if (!_entries.Remove(node.Value, out var entry))
                return;
            if (entry.Handle != IntPtr.Zero)
                NativeWevtapi.EvtClose(entry.Handle);
        }

        private sealed record CacheEntry(IntPtr Handle, LinkedListNode<string> Node);
    }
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
