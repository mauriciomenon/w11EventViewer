using System.Runtime.InteropServices;

namespace EvtxViewer.Core.Native;

internal static class WindowsSecurityCenterInterop
{
    public const uint WscSecurityProviderFirewall = 0x1;
    public const uint WscSecurityProviderAntivirus = 0x4;
}

[ComImport]
[Guid("17072F7B-9ABE-4A74-A261-1EB76B55107A")]
internal sealed class WscProductListCom;

[ComImport]
[Guid("722A338C-6E8E-4E72-AC27-1417FB0C81C2")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IWscProductList
{
    [DispId(1)]
    void Initialize(uint provider);

    [DispId(2)]
    int Count { get; }

    [DispId(3)]
    IWscProduct this[uint index]
    {
        [return: MarshalAs(UnmanagedType.Interface)]
        get;
    }
}

[ComImport]
[Guid("8C38232E-3A45-4A27-92B0-1A16A975F669")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IWscProduct
{
    [DispId(1)]
    string ProductName
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        get;
    }

    [DispId(2)]
    WscProductState ProductState { get; }

    [DispId(3)]
    WscSignatureStatus SignatureStatus { get; }

    [DispId(4)]
    string RemediationPath
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        get;
    }

    [DispId(5)]
    string ProductStateTimestamp
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        get;
    }

    [DispId(6)]
    string ProductGuid
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        get;
    }

    [DispId(7)]
    bool ProductIsDefault
    {
        [return: MarshalAs(UnmanagedType.Bool)]
        get;
    }
}

internal enum WscProductState
{
    On,
    Off,
    Snoozed,
    Expired
}

internal enum WscSignatureStatus
{
    UpToDate,
    OutOfDate
}
