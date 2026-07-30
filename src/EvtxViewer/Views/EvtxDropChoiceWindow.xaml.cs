using System.Windows;

namespace EvtxViewer.Views;

internal enum EvtxDropChoice
{
    Cancel,
    CurrentWindow,
    NewWindow
}

public partial class EvtxDropChoiceWindow : Window
{
    internal EvtxDropChoice Choice { get; private set; }

    public EvtxDropChoiceWindow(string path)
    {
        InitializeComponent();
        FilePathText.Text = path;
    }

    private void OnOpenCurrent(object sender, RoutedEventArgs e) => CloseWith(EvtxDropChoice.CurrentWindow);

    private void OnOpenNew(object sender, RoutedEventArgs e) => CloseWith(EvtxDropChoice.NewWindow);

    private void OnCancel(object sender, RoutedEventArgs e) => CloseWith(EvtxDropChoice.Cancel);

    private void CloseWith(EvtxDropChoice choice)
    {
        Choice = choice;
        DialogResult = choice != EvtxDropChoice.Cancel;
    }
}
