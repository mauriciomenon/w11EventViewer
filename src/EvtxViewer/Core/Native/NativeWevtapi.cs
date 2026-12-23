using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using EvtxViewer.Models;

namespace EvtxViewer.Core.Native;

/// <summary>
/// Assinaturas P/Invoke de wevtapi.dll. Constantes baseadas em winevt.h.
/// wevtapi existe em todo Windows desde Server 2008/Vista (cobre Server 2012+, Win10/11).
/// </summary>
internal static class NativeWevtapi
{
    private const string Wevtapi = "wevtapi.dll";

    // Flags de query
    public const uint EvtQueryChannelPath = 0x1;
    public const uint EvtQueryFilePath = 0x2;
    public const uint EvtQueryForwardDirection = 0x100;
    public const uint EvtQueryReverseDirection = 0x200;
    public const uint EvtQueryTolerateQueryErrors = 0x1000;

    // Flags de render
    public const uint EvtRenderEventValues = 0;
    public const uint EvtRenderEventXml = 1;
    public const uint EvtRenderBookmark = 2;

    // Flags de FormatMessage
    public const uint EvtFormatMessageEvent = 1;
    public const uint EvtFormatMessageLevel = 2;
    public const uint EvtFormatMessageTask = 3;
    public const uint EvtFormatMessageOpcode = 4;
    public const uint EvtFormatMessageKeyword = 5;
    public const uint EvtFormatMessageChannel = 6;
    public const uint EvtFormatMessageProvider = 7;
    public const uint EvtFormatMessageXml = 8;

    public const uint ErrorInsufficientBuffer = 122;
    public const uint ErrorNoMoreItems = 259;
    public const uint ErrorTimeout = 1460;
    public const uint ErrorInvalidParameter = 87;
    public const uint ErrorEvtFilterPredicateTooDeep = 15032;
    public const uint ErrorEvtQueryResultPosition = 15027;

    [DllImport(Wevtapi, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr EvtOpenChannelEnum(IntPtr session, uint flags);

    /// <summary>
    /// Itera nomes de channel a partir do handle de EvtOpenChannelEnum.
    /// Assinatura real: BOOL EvtNextChannelPath(EVT_HANDLE, LPWSTR*).
    /// A API aloca a string; caller libera com Marshal.FreeHGlobal.
    /// Retorna TRUE enquanto ha channel; FALSE com GetLastError==NoMoreItems no fim.
    /// </summary>
    /// <summary>
    /// Assinatura real (winevt.h): BOOL EvtNextChannelPath(EVT_HANDLE, DWORD bufSize, LPWSTR buf, PDWORD used).
    /// Igual ao padrao de EvtRender: primeira chamada com buf=IntPtr.Zero descobre o tamanho.
    /// </summary>
    [DllImport(Wevtapi, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EvtNextChannelPath(
        IntPtr enumHandle,
        uint channelPathBufferSize,
        IntPtr channelPathBuffer,
        out uint channelPathBufferUsed);

    [DllImport(Wevtapi, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr EvtQuery(
        IntPtr session,
        string path,
        string? query,
        uint flags,
        IntPtr reserved = default);

    [DllImport(Wevtapi, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EvtNext(
        IntPtr resultSet,
        uint eventsSize,
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] events,
        uint timeout,
        uint flags,
        out uint returned);

    [DllImport(Wevtapi, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EvtRender(
        IntPtr context,
        IntPtr fragment,
        uint flags,
        uint bufferSizeBytes,
        [Out] char[]? buffer,
        out uint bufferUsedBytes,
        out uint propertyCount);

    [DllImport(Wevtapi, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EvtFormatMessage(
        IntPtr publisherMetadata,
        IntPtr eventHandle,
        uint messageId,
        int valueCount,
        IntPtr values,
        uint flags,
        uint bufferSize,
        [Out] char[]? buffer,
        out uint bufferUsed);

    [DllImport(Wevtapi, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EvtClose(IntPtr objectHandle);

    [DllImport(Wevtapi, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr EvtCreateBookmark([MarshalAs(UnmanagedType.LPWStr)] string bookmarkXml);

    [DllImport(Wevtapi, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr EvtOpenPublisherMetadata(
        IntPtr session,
        string publisherId,
        string? logFilePath,
        uint locale,
        uint flags);

    /// <summary>Traduz GetLastError em Win32Exception para mensagem clara.</summary>
    public static Win32Exception LastError() => new Win32Exception(Marshal.GetLastWin32Error());
}
