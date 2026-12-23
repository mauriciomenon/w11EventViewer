using System.IO;
using EvtxViewer.Core;
using EvtxViewer.Services;
using EvtxViewer.Storage;
using EvtxViewer.ViewModels;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>Testes de quantas vezes a tela pede a analise, sem janela WPF.</summary>
public sealed class EventAnalysisViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly EventCache _cache;
    private readonly EventFilterViewModel _filters;
    private readonly EventAnalysisViewModel _analysis;
    private int _analysisRequests;

    public EventAnalysisViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "evtxviewer_analysis_vm_" + Guid.NewGuid().ToString("N")[..8]);
        _cache = new EventCache(Path.Combine(_tempDir, "events.db"));
        _filters = new EventFilterViewModel(RefreshGrid, () => true);
        _analysis = new EventAnalysisViewModel(
            new EventAnalysisService(_cache),
            new SecurityProductInventoryService(_ => { }),
            _filters,
            action =>
            {
                action();
                return Task.CompletedTask;
            },
            RefreshGrid,
            () => _analysisRequests++,
            _ => { },
            _ => { });
    }

    public void Dispose()
    {
        _analysis.Dispose();
        _filters.Dispose();
        _cache.Dispose();
        Directory.Delete(_tempDir, recursive: true);
    }

    /// <summary>Como MainViewModel: a consulta da grade repete a analise so no escopo do filtro.</summary>
    private void RefreshGrid()
    {
        if (_analysis.IsCurrentFilter)
            _analysisRequests++;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EscolherItemERecomecar_PedemAAnaliseUmaVezCada(bool currentFilter)
    {
        if (currentFilter)
            _analysis.UseCurrentFilterCommand.Execute(null);
        var item = new AnalysisItemViewModel(
            "item", "Item", 1, AnalysisProfileCatalog.GetSelection("security-logons"), _analysis.SelectFamilyCommand);

        _analysisRequests = 0;
        _analysis.SelectFamilyCommand.Execute(item);
        Assert.True(_filters.HasAnalysisSelection);
        Assert.Equal(1, _analysisRequests);

        _analysisRequests = 0;
        _analysis.RestartFiltersCommand.Execute(null);
        Assert.False(_filters.HasAnalysisSelection);
        Assert.Equal(1, _analysisRequests);
    }
}
