using System.IO;
using System.Windows;
using System.Windows.Threading;
using EvtxViewer.Models;
using EvtxViewer.Storage;
using EvtxViewer.ViewModels;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>Thread STA com Dispatcher, sem janela: o MainViewModel publica por Application.Current.</summary>
public sealed class WpfDispatcherFixture : IDisposable
{
    private readonly Thread _thread;

    public WpfDispatcherFixture()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        _thread = new Thread(() =>
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ready.SetResult(application.Dispatcher);
            Dispatcher.Run();
        })
        { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        Dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    public Dispatcher Dispatcher { get; }

    public void Dispose()
    {
        Dispatcher.InvokeShutdown();
        _thread.Join();
    }
}

/// <summary>Contratos de carga do MainViewModel, com cache temporario e sem ler log da maquina.</summary>
public sealed class MainViewModelTests : IClassFixture<WpfDispatcherFixture>, IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(60);

    private readonly Dispatcher _dispatcher;
    private readonly string _tempDir;
    private readonly EventCache _cache;

    public MainViewModelTests(WpfDispatcherFixture fixture)
    {
        _dispatcher = fixture.Dispatcher;
        _tempDir = Path.Combine(Path.GetTempPath(), "evtxviewer_tests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _cache = new EventCache(Path.Combine(_tempDir, "cache.sqlite"));
    }

    public void Dispose()
    {
        _cache.Dispose();
        try { Directory.Delete(_tempDir, true); } catch { /* best effort */ }
    }

    private static IEnumerable<EventRecord> Records(int count, string machine) =>
        Enumerable.Range(1, count).Select(id => new EventRecord
        {
            RecordId = id,
            TimeCreated = new DateTime(2026, 7, 24, 10, 30, 0),
            EventId = 7103,
            ProviderName = "Provider",
            Level = 4,
            LevelDisplayName = "Information",
            LogName = "System",
            MachineName = machine,
            Message = "Mensagem " + id,
            Xml = "<Event/>"
        });

    /// <summary>Arquivo .evtx de fachada, ja publicado no cache: abrir e sempre cache-hit.</summary>
    private string CreateCachedFile(string name, int count, string machine)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, name);
        var file = new FileInfo(path);
        var load = _cache.BeginLoad(
            LoadRequest.ForFile(path).CacheKey,
            $"{file.Length}:{file.LastWriteTimeUtc.Ticks}");
        _cache.InsertBatch(load, Records(count, machine));
        _cache.CompleteLoad(load);
        return path;
    }

    private async Task WithViewModelAsync(bool restoreLastLoad, Func<MainViewModel, Task> test)
    {
        var viewModel = await _dispatcher.InvokeAsync(() => new MainViewModel(_cache, restoreLastLoad));
        try
        {
            await test(viewModel);
        }
        finally
        {
            await _dispatcher.InvokeAsync(() => viewModel.DisposeAsync().AsTask()).Task.Unwrap();
        }
    }

    private async Task WaitUntilAsync(Func<bool> condition, string expectation)
    {
        var deadline = DateTime.UtcNow + WaitLimit;
        while (!await _dispatcher.InvokeAsync(condition))
        {
            Assert.True(DateTime.UtcNow < deadline, "Nao aconteceu: " + expectation);
            await Task.Delay(10);
        }
    }

    [Theory]
    [InlineData(true, "Fonte: Arquivo: ultimo.evtx")]
    [InlineData(false, "Fonte: nao selecionada")]
    public async Task Ultimo_log_so_e_restaurado_quando_pedido(bool restoreLastLoad, string expectedSource)
    {
        _cache.SetMeta("last_load", "File|" + CreateCachedFile("ultimo.evtx", 1, "PC-A"));

        await WithViewModelAsync(restoreLastLoad, async viewModel =>
            Assert.Equal(
                expectedSource,
                await _dispatcher.InvokeAsync(() => viewModel.ActiveSourceDisplay)));
    }
}
