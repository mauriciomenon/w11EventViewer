using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EvtxViewer.Core;
using EvtxViewer.ViewModels;

namespace EvtxViewer.Views;

public partial class MainWindow : Window
{
    private MainViewModel _vm = null!;
    private bool _shutdownStarted;
    private bool _shutdownComplete;

    public MainWindow() : this(null) { }

    public MainWindow(string? initialEvtxPath)
    {
        InitializeComponent();
        _vm = new MainViewModel(restoreLastLoad: !MainViewModel.IsEvtxFile(initialEvtxPath));
        DataContext = _vm;

        // CommandBinding global na janela: ApplicationCommands.Copy copia o texto
        // do alvo com foco. Habilita o ContextMenu "Copiar texto" (estilo global).
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, OnCopyExecuted, OnCopyCanExecute));

        // Ao falhar carga por acesso negado, pergunta se o usuario quer elevar (UAC).
        _vm.AdminElevationRequested += OnAdminElevationRequested;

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

        if (!string.IsNullOrWhiteSpace(initialEvtxPath))
        {
            Loaded += (_, _) => _vm.OpenEvtxPath(initialEvtxPath);
        }
    }

    private void OnExit(object sender, RoutedEventArgs e) => Close();

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _shutdownComplete)
            return;

        e.Cancel = true;
        if (_shutdownStarted)
            return;

        _shutdownStarted = true;
        _vm.AdminElevationRequested -= OnAdminElevationRequested;
        await _vm.DisposeAsync();
        _shutdownComplete = true;
        _ = Dispatcher.BeginInvoke(Close);
    }

    protected override void OnClosed(EventArgs e)
    {
        DataContext = null;
        base.OnClosed(e);
    }

    private void OnLogNodeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not LogNode node)
            return;

        switch (node.Action)
        {
            case LogNodeAction.Group:
            case LogNodeAction.Informational:
                break;
            case LogNodeAction.LoadChannel:
                _vm.OpenChannelCommand.Execute(node);
                break;
            case LogNodeAction.ApplyAnalysisSelection:
                _vm.ApplyAnalysisSelection(node);
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private void OnLogNodeExpanded(object sender, RoutedEventArgs e)
    {
        if (sender is TreeViewItem tvi && tvi.DataContext is LogNode
            { SystemKey: "application-service-logs" })
        {
            _vm.LoadAppServiceLogs();
        }
    }

    private void OnShowFiltersHelp(object sender, RoutedEventArgs e)
    {
        var dlg = new FiltersHelpWindow(_vm.LogTree) { Owner = this };
        dlg.ShowDialog();
    }

    private void OnIdDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is EventIdCount ec)
        {
            _vm.FilterByIdCommand.Execute(ec);
        }
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = GetDroppedEvtx(e.Data) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var path = GetDroppedEvtx(e.Data);
        e.Handled = true;
        if (path is null)
            return;

        var dialog = new EvtxDropChoiceWindow(path) { Owner = this };
        dialog.ShowDialog();
        switch (dialog.Choice)
        {
            case EvtxDropChoice.CurrentWindow:
                _vm.OpenEvtxPath(path);
                break;
            case EvtxDropChoice.NewWindow:
                _vm.OpenEvtxInNewWindow(path);
                break;
            case EvtxDropChoice.Cancel:
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private static string? GetDroppedEvtx(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop)
            || data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } paths)
        {
            return null;
        }

        return MainViewModel.IsEvtxFile(paths[0]) ? paths[0] : null;
    }

    /// <summary>Copia todo o conteudo do Log de Erros para a area de transferencia.</summary>
    private void OnCopyAllLog(object sender, RoutedEventArgs e)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var msg in _vm.LogMessages) sb.AppendLine(msg);
        CopyToClipboard(sb.ToString());
    }

    /// <summary>Reinicia o app com privilegios de administrador (UAC) para ler canal Security.</summary>
    private void OnRestartAsAdmin(object sender, RoutedEventArgs e) => RestartElevated();

    /// <summary>Dialogo: carga falhou por acesso negado. Pergunta se eleva via UAC.</summary>
    private void OnAdminElevationRequested(string label)
    {
        // So pergunta uma vez por sessao pra nao ficar chato em retry automatico.
        if (_adminAsked) return;
        _adminAsked = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (_shutdownStarted || !IsLoaded)
                return;

            var r = MessageBox.Show(this,
                $"O log '{label}' exige privilegios de administrador.\n\nDeseja reiniciar o programa como administrador?",
                "Acesso negado", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.Yes);
            if (r == MessageBoxResult.Yes) RestartElevated();
        });
    }
    private bool _adminAsked;

    /// <summary>Reinicia o processo elevando via UAC (Verb=runas) e fecha a janela atual.</summary>
    private void RestartElevated()
    {
        try
        {
            var exe = AppIdentity.FindExecutable()
                ?? throw new System.IO.FileNotFoundException("Executavel do aplicativo nao encontrado.");
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { Verb = "runas", UseShellExecute = true };
            System.Diagnostics.Process.Start(psi);
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Nao foi possivel elevar: " + ex.Message,
                "Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Lazy loading: ao rolar perto do fim da grid, promove mais uma pagina do buffer.</summary>
    private void OnEventsScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_vm.HasMoreToLoad) return;
        if (e.VerticalOffset <= 0 || e.ViewportHeight <= 0) return;
        // Dispara quando faltam <= 2 telas para o fim do que esta visivel.
        double remaining = e.ExtentHeight - (e.VerticalOffset + e.ViewportHeight);
        if (remaining <= e.ViewportHeight * 2)
        {
            _vm.PromotePage();
        }
    }

    private void OnEventsSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var direction = e.Column.SortDirection
            != System.ComponentModel.ListSortDirection.Ascending
            ? System.ComponentModel.ListSortDirection.Ascending
            : System.ComponentModel.ListSortDirection.Descending;

        foreach (var column in EventsGrid.Columns)
            column.SortDirection = null;
        e.Column.SortDirection = direction;
        _vm.ApplySort(e.Column.SortMemberPath, direction);
    }

    private void OnCopyRowCsv(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedEvent is null) return;
        var r = _vm.SelectedEvent;
        var fields = new[]
        {
            r.RecordId.ToString(),
            r.TimeCreated.ToString("yyyy-MM-dd HH:mm:ss"),
            r.ProviderName, r.EventId.ToString(), r.LevelDisplayName,
            r.LogName, r.MachineName, r.Message ?? ""
        };
        var csv = string.Join(",", fields.Select(ExportService.EscapeCsvField));
        CopyToClipboard(csv);
    }

    private void OnEventsPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
            return;
        if (ItemsControl.ContainerFromElement(EventsGrid, source) is DataGridRow row)
            row.IsSelected = true;
    }

    private static void OnCopyCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = GetTargetText(e.Source as DependencyObject) is not null;
        e.Handled = true;
    }

    private void OnCopyExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        var text = GetTargetText(e.Source as DependencyObject);
        if (string.IsNullOrEmpty(text)) return;
        CopyToClipboard(text);
        e.Handled = true;
    }

    private void CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex)
        {
            _vm.Log("Falha ao copiar para area de transferencia: " + ex.Message);
        }
    }

    private static string? GetTargetText(DependencyObject? source)
    {
        if (source is null) return null;
        return source switch
        {
            System.Windows.Controls.TextBox tb => tb.SelectedText.Length > 0 ? tb.SelectedText : tb.Text,
            TextBlock t => t.Text,
            System.Windows.Documents.Run run => run.Text,
            System.Windows.Controls.ListBoxItem li => li.Content?.ToString(),
            System.Windows.Controls.ListBox lb => lb.SelectedItem?.ToString(),
            _ => null
        };
    }
}
