using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using EvtxViewer.ViewModels;

namespace EvtxViewer.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var vm = new MainViewModel();
        DataContext = vm;

        // Glue: liga cada ColumnToggle do ViewModel a Visibility da DataGridColumn.
        // Mapa key -> coluna (x:Name no XAML).
        var colByName = new System.Collections.Generic.Dictionary<string, DataGridColumn>
        {
            ["RecordId"] = ColRecordId,
            ["TimeCreated"] = ColTimeCreated,
            ["ProviderName"] = ColProviderName,
            ["EventId"] = ColEventId,
            ["LevelDisplayName"] = ColLevelDisplayName,
            ["LogName"] = ColLogName,
            ["MachineName"] = ColMachineName,
            ["Message"] = ColMessage,
        };

        foreach (var toggle in vm.Columns)
        {
            if (colByName.TryGetValue(toggle.Key, out var col))
            {
                col.Visibility = toggle.IsVisible ? Visibility.Visible : Visibility.Collapsed;
                toggle.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ColumnToggle.IsVisible))
                        col.Visibility = toggle.IsVisible ? Visibility.Visible : Visibility.Collapsed;
                };
            }
        }

        // Carrega lista de channels disponiveis ao abrir (lazy, em background).
        Loaded += (_, _) => vm.RefreshAvailableChannels();
    }
}
