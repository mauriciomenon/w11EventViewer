using System.ComponentModel;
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
            throw new EvtxReadException(
                $"Falha ao abrir {(isFile ? "arquivo" : "channel")}. {NativeWevtapi.LastError().Message}: {pathOrChannel}");

        try
        {
            var buffer = new IntPtr[BatchSize];
            while (!ct.IsCancellationRequested)
            {
                if (!NativeWevtapi.EvtNext(query, BatchSize, buffer, 0xFFFFFFFF, 0, out uint returned))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == NativeWevtapi.ErrorNoMoreItems)
                        yield break;
                    throw new EvtxReadException(
                        $"EvtNext falhou (erro {err}): {new Win32Exception(err).Message}");
                }

                for (int i = 0; i < returned; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var h = buffer[i];
                    EventRecord? rec = null;
                    try { rec = BuildRecord(h); }
                    catch (EvtxRecordException) { rec = null; }
                    finally { if (h != IntPtr.Zero) NativeWevtapi.EvtClose(h); }
                    if (rec is not null) yield return rec;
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
            // Buffer unico grande: nomes de channel raramente passam de 1KB.
            // Uma chamada por item (nao usar probe, que avanca o enumerador duas vezes).
            const int BufChars = 1024;
            const int BufBytes = BufChars * 2;
            var ptr = Marshal.AllocHGlobal(BufBytes);
            try
            {
                while (true)
                {
                    bool ok = NativeWevtapi.EvtNextChannelPath(enumHandle, BufChars, ptr, out uint used);
                    int err = Marshal.GetLastWin32Error();

                    if (!ok)
                    {
                        if (err == NativeWevtapi.ErrorNoMoreItems)
                            break;
                        if (err == NativeWevtapi.ErrorInsufficientBuffer)
                            continue;
                        throw new EvtxReadException($"EvtNextChannelPath falhou: {new Win32Exception(err).Message}");
                    }

                    // used esta em CHARS (Wide), nao bytes. used ja inclui o null terminator.
                    int charCount = (int)used;
                    if (charCount > 0)
                    {
                        var chars = new char[charCount];
                        Marshal.Copy(ptr, chars, 0, charCount);
                        int len = Array.IndexOf(chars, '\0');
                        if (len < 0) len = charCount;
                        result.Add(new string(chars, 0, len));
                    }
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

    private static EventRecord BuildRecord(IntPtr eventHandle)
    {
        var xml = RenderString(eventHandle, NativeWevtapi.EvtRenderEventXml);
        if (string.IsNullOrEmpty(xml))
            throw new EvtxRecordException("Render XML retornou vazio.");

        // Parse defensivo: evento corrompido vira EvtxRecordException (tratado acima).
        EventXmlParser.Parsed parsed;
        try { parsed = EventXmlParser.Parse(xml); }
        catch (Exception ex) { throw new EvtxRecordException("XML invalido: " + ex.Message); }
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
            Message = TryFormatMessage(eventHandle, parsed.ProviderName)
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

    private static string? TryFormatMessage(IntPtr eventHandle, string provider)
    {
        if (string.IsNullOrEmpty(provider))
            return null;
        try
        {
            var pubMeta = NativeWevtapi.EvtOpenPublisherMetadata(
                IntPtr.Zero, provider, null, 0, 0);
            if (pubMeta == IntPtr.Zero)
                return null;
            try
            {
                NativeWevtapi.EvtFormatMessage(pubMeta, eventHandle, 0, 0, IntPtr.Zero,
                    NativeWevtapi.EvtFormatMessageEvent, 0, null, out uint needed);
                if (needed == 0)
                    return null;
                var buf = new char[needed];
                if (NativeWevtapi.EvtFormatMessage(pubMeta, eventHandle, 0, 0, IntPtr.Zero,
                        NativeWevtapi.EvtFormatMessageEvent, (uint)buf.Length, buf, out _))
                {
                    int len = (int)needed - 1;
                    return len <= 0 ? null : new string(buf, 0, len);
                }
                return null;
            }
            finally
            {
                NativeWevtapi.EvtClose(pubMeta);
            }
        }
        catch
        {
            // Publisher metadata pode nao estar disponivel (log exportado de outra maquina).
            return null;
        }
    }
}

public sealed class EvtxReadException(string message) : Exception(message);
public sealed class EvtxRecordException(string message) : Exception(message);
