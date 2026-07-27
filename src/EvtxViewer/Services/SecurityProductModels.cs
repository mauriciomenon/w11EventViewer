namespace EvtxViewer.Services;

internal enum SecurityProductKind
{
    Antivirus,
    Firewall
}

internal enum SecurityProductState
{
    On,
    Off,
    Snoozed,
    Expired,
    Unknown
}

internal enum SecuritySignatureState
{
    UpToDate,
    OutOfDate,
    NotApplicable,
    Unknown
}

internal enum SecurityProductInventoryAvailability
{
    Available,
    PartiallyAvailable,
    NotSupported,
    Unavailable
}

internal sealed record SecurityProductInfo(
    SecurityProductKind Kind,
    string Name,
    string? ProfileId,
    SecurityProductState State,
    SecuritySignatureState Signature,
    string Timestamp,
    string RemediationPath,
    string ProductGuid,
    bool IsDefault);

internal sealed record SecurityProductInventoryResult(
    IReadOnlyList<SecurityProductInfo> Products,
    SecurityProductInventoryAvailability Availability,
    string? AvailabilityMessage);
