using EvtxViewer.Models;

namespace EvtxViewer.Services;

internal static class MicrosoftDocumentationResolver
{
    private const string WindowsUpdateLogs =
        "https://learn.microsoft.com/en-us/windows/deployment/update/windows-update-logs";
    private const string WindowsInstallerLogging =
        "https://learn.microsoft.com/en-us/windows/win32/msi/event-logging";

    public static string GetUrl(EventRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.ProviderName switch
        {
            "MsiInstaller" => WindowsInstallerLogging,
            "Microsoft-Windows-WindowsUpdateClient" => WindowsUpdateLogs,
            _ => "https://learn.microsoft.com/en-us/search/?terms=" + Uri.EscapeDataString(
                $"{record.ProviderName} Event ID {record.EventId}")
        };
    }
}
