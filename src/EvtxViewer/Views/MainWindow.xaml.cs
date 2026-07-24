using System.Windows;
using EvtxViewer.ViewModels;

namespace EvtxViewer.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }
}
