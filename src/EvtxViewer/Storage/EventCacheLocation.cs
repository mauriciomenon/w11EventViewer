using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace EvtxViewer.Storage;

internal static class EventCacheLocation
{
    public static string GetDefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "smin_event_viewer",
        "events-" + ReadMachineGuid() + ".sqlite");

    private static string ReadMachineGuid()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string value
                && !string.IsNullOrWhiteSpace(value))
            {
                return SanitizeFileName(value);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine("Falha ao ler MachineGuid: " + ex.Message);
        }

        return "unknown";
    }

    private static string SanitizeFileName(string value)
    {
        var result = new StringBuilder(value.Length);
        var invalidCharacters = Path.GetInvalidFileNameChars();
        foreach (var character in value)
            result.Append(invalidCharacters.Contains(character) ? '_' : character);
        return result.ToString();
    }
}
