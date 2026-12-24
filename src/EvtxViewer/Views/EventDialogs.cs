using System.Windows;
using EvtxViewer.ViewModels;
using Microsoft.Win32;

namespace EvtxViewer.Views;

internal sealed class EventDialogs : IEventDialogs
{
    public string? SelectEvtxFile()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Windows Event Log (*.evtx)|*.evtx|Todos (*.*)|*.*",
            Title = "Selecionar arquivo .evtx"
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? SelectEventExport(string extension)
    {
        var stamp = DateTime.Now.ToString("yyyyMMddTHHmm", System.Globalization.CultureInfo.InvariantCulture);
        var dialog = new SaveFileDialog
        {
            Filter = extension switch
            {
                ".csv" => "CSV (*.csv)|*.csv",
                ".json" => "JSON (*.json)|*.json",
                ".xml" => "XML (*.xml)|*.xml",
                _ => "Todos (*.*)|*.*"
            },
            FileName = $"eventos_filtrados_{stamp}{extension}"
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? SelectIdExport()
    {
        var stamp = DateTime.Now.ToString("yyyyMMddTHHmm", System.Globalization.CultureInfo.InvariantCulture);
        var dialog = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"ids_contagem_{stamp}.csv"
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? SelectAnalysisExport()
    {
        var stamp = DateTime.Now.ToString("yyyyMMddTHHmm", System.Globalization.CultureInfo.InvariantCulture);
        var dialog = new SaveFileDialog
        {
            Filter = "Arquivo ZIP (*.zip)|*.zip",
            DefaultExt = ".zip",
            FileName = $"resumo_analise_{stamp}.zip"
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public void ShowAbout(string message) =>
        MessageBox.Show(message, "Sobre", MessageBoxButton.OK, MessageBoxImage.Information);

    public bool Confirm(string title, string question) =>
        MessageBox.Show(
            question, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
        == MessageBoxResult.Yes;
}
