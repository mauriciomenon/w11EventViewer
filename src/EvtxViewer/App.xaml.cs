using System.IO;
using System.Windows;
using System.Windows.Threading;
using EvtxViewer.Services;
using EvtxViewer.ViewModels;
using EvtxViewer.Views;

namespace EvtxViewer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        base.OnStartup(e);

        var initialEvtx = e.Args.Length == 1
            && string.Equals(Path.GetExtension(e.Args[0]), ".evtx", StringComparison.OrdinalIgnoreCase)
            ? e.Args[0]
            : null;
        var window = new MainWindow(initialEvtx);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ReportUnhandledException("DispatcherUnhandledException", e.Exception);
        e.Handled = true;
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        ReportUnhandledException("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private void ReportUnhandledException(string operation, Exception exception)
    {
        var viewModel = MainWindow?.DataContext as MainViewModel;
        RuntimeDiagnostics.Write(operation, exception, viewModel?.ActiveSourceDisplay);
        if (viewModel is null)
            return;
        viewModel.Log("ERRO recuperavel em " + operation + ": " + exception);
    }
}
