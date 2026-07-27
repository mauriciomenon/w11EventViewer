using System.Diagnostics;
using System.Runtime.InteropServices;
using EvtxViewer.Core;
using EvtxViewer.Core.Native;

namespace EvtxViewer.Services;

internal sealed class SecurityProductInventoryService
{
    private readonly Action<string> _log;
    private readonly Func<object> _createProductList;
    private readonly Action<object?> _releaseComObject;

    public SecurityProductInventoryService(
        Action<string>? log = null,
        Func<object>? createProductList = null,
        Action<object?>? releaseComObject = null)
    {
        _log = log ?? (static message => Trace.WriteLine(message));
        _createProductList = createProductList ?? (static () => new WscProductListCom());
        _releaseComObject = releaseComObject ?? ReleaseComObject;
    }

    public Task<SecurityProductInventoryResult> QueryAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Query(cancellationToken), cancellationToken);

    private SecurityProductInventoryResult Query(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
            return NotSupported("Windows Security Center inventory requires Windows.");

        var products = new List<SecurityProductInfo>();
        var failedProviders = 0;
        foreach (var (kind, provider) in Providers)
        {
            try
            {
                QueryProvider(products, kind, provider, cancellationToken);
            }
            catch (Exception ex) when (IsProviderUnavailable(ex))
            {
                cancellationToken.ThrowIfCancellationRequested();
                failedProviders++;
                LogUnavailableProvider(kind, ex);
            }
            cancellationToken.ThrowIfCancellationRequested();
        }

        return failedProviders switch
        {
            0 => new SecurityProductInventoryResult(
                products.AsReadOnly(),
                SecurityProductInventoryAvailability.Available,
                null),
            1 => new SecurityProductInventoryResult(
                products.AsReadOnly(),
                SecurityProductInventoryAvailability.PartiallyAvailable,
                "Some Windows Security Center providers are unavailable."),
            _ => Unavailable()
        };
    }

    private void QueryProvider(
        List<SecurityProductInfo> products,
        SecurityProductKind kind,
        uint provider,
        CancellationToken cancellationToken)
    {
        object? productListCom = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            productListCom = _createProductList();
            var productList = (IWscProductList)(productListCom
                ?? throw new InvalidCastException("The COM product list is null."));
            cancellationToken.ThrowIfCancellationRequested();
            productList.Initialize(provider);
            cancellationToken.ThrowIfCancellationRequested();
            var count = productList.Count;
            cancellationToken.ThrowIfCancellationRequested();

            for (uint index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IWscProduct? product = null;
                try
                {
                    product = productList[index];
                    cancellationToken.ThrowIfCancellationRequested();
                    if (product is null)
                    {
                        LogInvalidProduct(
                            kind,
                            index,
                            new InvalidOperationException("The COM product is null."));
                        continue;
                    }
                    products.Add(ReadProduct(product, kind, cancellationToken));
                }
                catch (COMException ex)
                {
                    LogInvalidProduct(kind, index, ex);
                }
                catch (InvalidCastException ex)
                {
                    LogInvalidProduct(kind, index, ex);
                }
                catch (ArgumentException ex)
                {
                    LogInvalidProduct(kind, index, ex);
                }
                finally
                {
                    _releaseComObject(product);
                }
            }
        }
        finally
        {
            _releaseComObject(productListCom);
        }
    }

    private static SecurityProductInfo ReadProduct(
        IWscProduct product,
        SecurityProductKind kind,
        CancellationToken cancellationToken)
    {
        var name = product.ProductName ?? string.Empty;
        cancellationToken.ThrowIfCancellationRequested();
        var state = product.ProductState;
        cancellationToken.ThrowIfCancellationRequested();
        var signature = kind == SecurityProductKind.Firewall
            ? SecuritySignatureState.NotApplicable
            : MapSignature(product.SignatureStatus);
        cancellationToken.ThrowIfCancellationRequested();
        var remediationPath = product.RemediationPath ?? string.Empty;
        cancellationToken.ThrowIfCancellationRequested();
        var timestamp = product.ProductStateTimestamp ?? string.Empty;
        cancellationToken.ThrowIfCancellationRequested();
        var productGuid = product.ProductGuid ?? string.Empty;
        cancellationToken.ThrowIfCancellationRequested();
        var isDefault = product.ProductIsDefault;
        cancellationToken.ThrowIfCancellationRequested();

        return new SecurityProductInfo(
            kind,
            name,
            AnalysisProfileCatalog.MatchProduct(name)?.Id,
            MapState(state),
            signature,
            timestamp,
            remediationPath,
            productGuid,
            isDefault);
    }

    private static SecurityProductInventoryResult Unavailable() =>
        new(
            Array.Empty<SecurityProductInfo>(),
            SecurityProductInventoryAvailability.Unavailable,
            "Windows Security Center inventory is unavailable.");

    private static SecurityProductInventoryResult NotSupported(string message) =>
        new(
            Array.Empty<SecurityProductInfo>(),
            SecurityProductInventoryAvailability.NotSupported,
            message);

    private void LogUnavailableProvider(SecurityProductKind kind, Exception ex) =>
        _log($"Windows Security Center {kind} provider is unavailable: {ex}");

    private void LogInvalidProduct(
        SecurityProductKind kind,
        uint index,
        Exception ex) =>
        _log($"Windows Security Center {kind} product {index} is invalid: {ex}");

    private static bool IsProviderUnavailable(Exception ex) => ex is COMException
        or InvalidCastException
        or PlatformNotSupportedException
        or UnauthorizedAccessException;

    private static IReadOnlyList<(SecurityProductKind Kind, uint Provider)> Providers { get; } =
    [
        (SecurityProductKind.Antivirus, WindowsSecurityCenterInterop.WscSecurityProviderAntivirus),
        (SecurityProductKind.Firewall, WindowsSecurityCenterInterop.WscSecurityProviderFirewall)
    ];

    private static SecurityProductState MapState(WscProductState state) => state switch
    {
        WscProductState.On => SecurityProductState.On,
        WscProductState.Off => SecurityProductState.Off,
        WscProductState.Snoozed => SecurityProductState.Snoozed,
        WscProductState.Expired => SecurityProductState.Expired,
        _ => SecurityProductState.Unknown
    };

    private static SecuritySignatureState MapSignature(WscSignatureStatus signature) => signature switch
    {
        WscSignatureStatus.UpToDate => SecuritySignatureState.UpToDate,
        WscSignatureStatus.OutOfDate => SecuritySignatureState.OutOfDate,
        _ => SecuritySignatureState.Unknown
    };

    private static void ReleaseComObject(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance))
            Marshal.FinalReleaseComObject(instance);
    }
}
