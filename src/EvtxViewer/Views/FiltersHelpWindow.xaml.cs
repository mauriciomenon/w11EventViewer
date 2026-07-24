using System.Text;
using System.Windows;
using EvtxViewer.ViewModels;

namespace EvtxViewer.Views;

public partial class FiltersHelpWindow : Window
{
    public FiltersHelpWindow(System.Collections.ObjectModel.ObservableCollection<LogNode> tree)
    {
        InitializeComponent();
        ContentBox.Text = BuildText(tree);
    }

    private static string BuildText(System.Collections.ObjectModel.ObservableCollection<LogNode> tree)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== FILTROS PERSONALIZADOS DO smin_event_viewer ===");
        sb.AppendLine();
        foreach (var group in tree)
        {
            if (!group.IsGroup) continue;
            foreach (var node in group.Children)
            {
                if (string.IsNullOrEmpty(node.FilterIds)) continue;
                sb.AppendLine($"# {node.Name}");
                sb.AppendLine($"  Channel: {node.ChannelName}");
                sb.AppendLine($"  IDs: {node.FilterIds}");
                if (!string.IsNullOrEmpty(node.Description))
                    sb.AppendLine($"  Desc: {node.Description}");
                sb.AppendLine();
            }
        }
        return sb.ToString();
    }

    private void OnCopyAll(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(ContentBox.Text); }
        catch { /* Clipboard pode falhar em alguns ambientes */ }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
