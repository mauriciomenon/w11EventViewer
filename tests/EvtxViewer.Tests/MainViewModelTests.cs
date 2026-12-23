using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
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
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);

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
        var viewModel = await _dispatcher.InvokeAsync(() => new MainViewModel(_cache, new NoDialogs(), restoreLastLoad));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Carga_antiga_encerrada_nao_cancela_consulta_do_arquivo_em_cache(bool oldLoadFails)
    {
        // Muitos eventos e ordenacao por mensagem: a consulta ainda roda quando a carga antiga termina.
        var cached = CreateCachedFile("cache.evtx", 20_000, "PC-A");
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();

        IEnumerable<EventRecord> OldLoad(CancellationToken token)
        {
            started.Set();
            release.Wait(WaitLimit, CancellationToken.None);
            if (oldLoadFails)
                throw new IOException("falha da carga antiga");
            token.ThrowIfCancellationRequested();
            yield break;
        }

        await WithViewModelAsync(restoreLastLoad: false, async viewModel =>
        {
            await _dispatcher.InvokeAsync(() =>
            {
                viewModel.ApplySort(nameof(EventRecord.Message), ListSortDirection.Ascending);
                viewModel.StartLoad(OldLoad, "antiga", LoadRequest.ForFile(cached) with
                {
                    CacheKey = "file:antiga"
                });
            });
            Assert.True(started.Wait(WaitLimit));

            await _dispatcher.InvokeAsync(() =>
            {
                viewModel.OpenEvtxPath(cached);
                release.Set();
            });

            await WaitUntilAsync(() => viewModel.Events.Count > 0, "grade preenchida pelo cache");
        });
    }

    [Fact]
    public async Task Host_do_arquivo_e_lido_fora_da_thread_da_tela_e_so_vale_para_a_carga_atual()
    {
        // O segundo arquivo e bem maior: o host do primeiro fica pronto enquanto o segundo ainda e lido.
        var first = CreateCachedFile("primeiro.evtx", 1, "PC-A");
        var second = CreateCachedFile("segundo.evtx", 20_000, "PC-B");
        var published = new List<string>();

        await WithViewModelAsync(restoreLastLoad: false, async viewModel =>
        {
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.ActiveHostDisplay))
                    published.Add(viewModel.ActiveHostDisplay);
            };

            await _dispatcher.InvokeAsync(() =>
            {
                viewModel.OpenEvtxPath(first);
                viewModel.OpenEvtxPath(second);
                Assert.Equal("Host: carregando", viewModel.ActiveHostDisplay);
            });

            await WaitUntilAsync(() => viewModel.ActiveHostDisplay == "Host: PC-B", "host do segundo arquivo");
        });

        Assert.DoesNotContain("Host: PC-A", published);
    }

    [Fact]
    public async Task Filtro_sem_resultado_nao_repete_a_consulta_a_cada_lote()
    {
        const int batches = 20;
        const int batchSize = 1000;
        const int resetsPerQuery = 2; // a grade e limpa ao iniciar e ao publicar a consulta
        var path = Path.Combine(_tempDir, "carga.evtx");
        File.WriteAllText(path, "carga");

        // Pausa por lote: da tempo de cada consulta terminar antes do lote seguinte.
        static IEnumerable<EventRecord> SlowLoad() => Records(batches * batchSize, "PC-A").Select(record =>
        {
            if (record.RecordId % batchSize == 1)
                Thread.Sleep(30);
            return record;
        });

        await WithViewModelAsync(restoreLastLoad: false, async viewModel =>
        {
            var resets = 0;
            var elapsed = Stopwatch.StartNew();
            await _dispatcher.InvokeAsync(() =>
            {
                viewModel.StartLoad(_ => SlowLoad(), "carga", LoadRequest.ForFile(path) with { FilterIds = "999999" });
                viewModel.Events.CollectionChanged += (_, e) =>
                {
                    if (e.Action == NotifyCollectionChangedAction.Reset)
                        resets++;
                };
            });
            await WaitUntilAsync(() => !viewModel.IsLoading, "fim da carga");

            // Uma consulta no primeiro lote, uma no fim e no maximo uma por intervalo no meio.
            var allowedQueries = 2 + (int)(elapsed.Elapsed / MainViewModel.LoadingQueryInterval);
            Assert.InRange(resets, 1, allowedQueries * resetsPerQuery);
        });
    }

    [Fact]
    public async Task Grade_e_preenchida_no_primeiro_lote_com_a_carga_em_andamento()
    {
        var path = Path.Combine(_tempDir, "carga.evtx");
        File.WriteAllText(path, "carga");
        using var release = new ManualResetEventSlim();

        IEnumerable<EventRecord> OneBatchThenWait()
        {
            foreach (var record in Records(1000, "PC-A"))
                yield return record;
            release.Wait(WaitLimit);
        }

        await WithViewModelAsync(restoreLastLoad: false, async viewModel =>
        {
            await _dispatcher.InvokeAsync(() =>
                viewModel.StartLoad(_ => OneBatchThenWait(), "carga", LoadRequest.ForFile(path)));
            try
            {
                await WaitUntilAsync(
                    () => viewModel.IsLoading && viewModel.Events.Count > 0,
                    "grade preenchida durante a carga");
            }
            finally
            {
                release.Set();
            }
        });
    }

    [Fact]
    public async Task Atualizar_arquivo_apagado_encerra_a_carga_com_erro()
    {
        var path = CreateCachedFile("apagado.evtx", 1, "PC-A");

        await WithViewModelAsync(restoreLastLoad: false, async viewModel =>
        {
            await _dispatcher.InvokeAsync(() => viewModel.OpenEvtxPath(path));
            File.Delete(path);

            // Excecao fora do comando e capturada aqui para conferir o estado que fica na tela.
            await _dispatcher.InvokeAsync(() => Record.Exception(() => viewModel.RefreshCommand.Execute(null)));

            await _dispatcher.InvokeAsync(() =>
            {
                Assert.False(viewModel.IsLoading);
                Assert.StartsWith("Erro: ", viewModel.StatusText);
                Assert.Equal("Host: nao informado", viewModel.ActiveHostDisplay);
            });
        });
    }
}
