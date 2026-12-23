using EvtxViewer.ViewModels;

namespace EvtxViewer.Tests;

/// <summary>Dialogos para teste sem janela: ninguem escolhe arquivo nem confirma nada.</summary>
internal sealed class NoDialogs : IEventDialogs
{
    public string? SelectEvtxFile() => null;

    public string? SelectEventExport(string extension) => null;

    public string? SelectIdExport() => null;

    public string? SelectAnalysisExport() => null;

    public void ShowAbout(string message)
    {
    }

    public bool Confirm(string title, string question) => false;
}
