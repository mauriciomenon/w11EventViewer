namespace EvtxViewer.ViewModels;

/// <summary>
/// Dialogos que o ViewModel pede e a camada de Views mostra. A interface fica aqui para o
/// ViewModel nao depender de janela nem de Microsoft.Win32.
/// </summary>
public interface IEventDialogs
{
    string? SelectEvtxFile();

    string? SelectEventExport(string extension);

    string? SelectIdExport();

    string? SelectAnalysisExport();

    void ShowAbout(string message);

    bool Confirm(string title, string question);
}
