using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EvtxViewer.ViewModels;

namespace EvtxViewer.Views;

public partial class MainWindow : Window
{
    private MainViewModel _vm = null!;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        // Glue: liga cada ColumnToggle do ViewModel a Visibility da DataGridColumn.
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

        foreach (var toggle in _vm.Columns)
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
    }

    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void OnLogNodeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is TreeViewItem tvi && tvi.DataContext is LogNode node
            && !node.IsGroup && !string.IsNullOrEmpty(node.ChannelName))
        {
            _vm.OpenChannelCommand.Execute(node);
        }
    }

    private void OnLogNodeExpanded(object sender, RoutedEventArgs e)
    {
        if (sender is TreeViewItem tvi && tvi.DataContext is LogNode { IsDynamic: true })
        {
            _vm.LoadAppServiceLogs();
        }
    }
}
