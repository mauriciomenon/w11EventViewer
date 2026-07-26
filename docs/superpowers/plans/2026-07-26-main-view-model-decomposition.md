# MainViewModel Decomposition Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Reduzir o tamanho e as responsabilidades do `MainViewModel` sem alterar layout, comportamento ou bindings visuais observaveis.

**Architecture:** Mover estado e comandos de filtro para um view model composto, mantendo no `MainViewModel` somente a coordenacao entre carga, consulta e UI. Mover dialogs WPF para um servico de apresentacao concreto, sem interface ou wrapper adicional. A validacao usa somente os 50 testes existentes e harnesses externos.

**Tech Stack:** C# 14, .NET 10, WPF, SQLite.

## Global Constraints

- Nao criar branch, worktree, PR ou novos testes no repositorio.
- Nao alterar posicao, estilo ou fluxo visual da interface.
- Nao mover IO de volta para o `MainViewModel`.
- Preservar cancelamento, geracoes e descarte das operacoes.
- Validar com build Release, testes existentes, formatacao e smoke visual.

---

### Task 1: Extrair estado e comandos de filtro

**Files:**
- Create: `src/EvtxViewer/ViewModels/EventFilterViewModel.cs`
- Modify: `src/EvtxViewer/ViewModels/MainViewModel.cs`
- Modify: `src/EvtxViewer/Views/MainWindow.xaml`
- Modify: `src/EvtxViewer/ViewModels/ViewStateModels.cs`

**Interfaces:**
- Consumes: `EventFilter`, `EventIdCount`, `SeverityToggle`, `FilterSnapshot`.
- Produces: `EventFilterViewModel.BuildFilter()`, `ApplyPreset(string?)`, `FilterById(EventIdCount)`, `ApplyCommand`, `ClearCommand`, `UndoCommand`.

- [ ] **Step 1: Criar o componente de filtro**

```csharp
public sealed class EventFilterViewModel : ViewModelBase, IDisposable
{
    public EventFilter BuildFilter();
    public void ApplyPreset(string? filterIds);
    public ICommand ApplyCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand UndoCommand { get; }
    public ObservableCollection<SeverityToggle> Severities { get; }
}
```

- [ ] **Step 2: Mover debounce, snapshot, limpeza e construcao do filtro**

O componente deve possuir os campos de texto, severidades, ocorrencia minima, snapshot de undo e `DispatcherTimer`. Alteracoes automaticas chamam a acao de refresh recebida no construtor.

- [ ] **Step 3: Compor o filtro no MainViewModel**

```csharp
public EventFilterViewModel Filters { get; }
```

Substituir acessos aos campos removidos por `Filters.BuildFilter()`, `Filters.MinOccurrences` e `Filters.ApplyPreset(...)`.

- [ ] **Step 4: Atualizar somente os caminhos de binding**

Usar `Filters.SearchText`, `Filters.ExcludeText`, `Filters.IdFilterText`, `Filters.ProviderFilterText`, `Filters.ExcludeIdFilterText`, `Filters.MinOccurrences`, `Filters.Severities`, `Filters.ApplyCommand`, `Filters.ClearCommand` e `Filters.UndoCommand`. Nao alterar elementos ou layout.

- [ ] **Step 5: Validar**

```text
dotnet format smin_event_viewer.sln --verify-no-changes --no-restore
dotnet build smin_event_viewer.sln -c Release --no-restore
dotnet test tests/EvtxViewer.Tests/EvtxViewer.Tests.csproj -c Release --no-build --no-restore
```

### Task 2: Extrair coordenacao de exportacao

**Files:**
- Create: `src/EvtxViewer/Services/EventExportCoordinator.cs`
- Modify: `src/EvtxViewer/ViewModels/MainViewModel.cs`

**Interfaces:**
- Consumes: `CachedEventExporter`, `CacheLoad`, `EventFilter`, `EventSort`.
- Produces: `StartEventsAsync(...)`, `StartIdsAsync(...)`, `Cancel()`, `Supersede()` e `IsRunning`.

- [ ] **Step 1: Criar snapshot e coordenador**

```csharp
internal sealed record EventExportSnapshot(
    CacheLoad Load,
    EventFilter Filter,
    int MinOccurrences,
    EventSort Sort);

internal sealed class EventExportCoordinator
{
    public bool IsRunning { get; }
    public Task StartEventsAsync(
        EventExportSnapshot snapshot,
        string extension,
        string destination);
    public Task StartIdsAsync(
        EventExportSnapshot snapshot,
        string destination);
    public void Cancel();
    public void Supersede();
}
```

O coordenador deve possuir geracao, `CancellationTokenSource`, maquina de estados e um unico caminho de cleanup. `Cancel()` preserva a geracao para exibir cancelamento solicitado; `Supersede()` invalida a geracao antes de cancelar para impedir que export antigo sobrescreva o status de uma nova carga.

- [ ] **Step 2: Integrar ao MainViewModel**

Remover `_exporter`, `_exportCts`, `_exportGeneration`, `_isExporting`, `_activeExportTask`, `IsCurrentExport` e os dois blocos duplicados de execucao. Manter os quatro comandos publicos e encaminhar todo task retornado por `TrackTask`.

- [ ] **Step 3: Preservar lifecycle**

`StartLoad` deve chamar `Supersede()`, cancelamento do usuario deve chamar `Cancel()` e dispose deve invalidar e aguardar os tasks rastreados antes de descartar o cache.

- [ ] **Step 4: Validar**

Repetir build, testes existentes e formatacao. Confirmar que iniciar carga durante export nao permite status antigo e que nenhum caminho descarta o cache antes do task.

### Task 3: Extrair dialogs WPF

**Files:**
- Create: `src/EvtxViewer/Services/EventDialogService.cs`
- Modify: `src/EvtxViewer/ViewModels/MainViewModel.cs`

**Interfaces:**
- Produces: `SelectEvtxFile()`, `SelectEventExport(string)`, `SelectIdExport()`, `ShowAbout(string)`.

- [ ] **Step 1: Criar o servico concreto**

```csharp
internal sealed class EventDialogService
{
    public string? SelectEvtxFile();
    public string? SelectEventExport(string extension);
    public string? SelectIdExport();
    public void ShowAbout(string message);
}
```

- [ ] **Step 2: Substituir dialogs no MainViewModel**

O view model deve receber apenas caminhos ou delegar a exibicao do texto. Remover imports de `Microsoft.Win32` e chamadas diretas a `MessageBox`.

- [ ] **Step 3: Validar e medir**

Repetir build, testes e formatacao. Registrar a nova contagem de linhas e confirmar que o XAML nao teve mudanca estrutural.

### Task 4: Validar um milhao de eventos EVTX reais

**Files:**
- Create outside repository: `%TEMP%\smin-event-evtx-million-20260726\*`

**Interfaces:**
- Consumes: `test_data/sample_system.evtx`, `EvtxReader`, `EventLoadService`, `EventCache`.
- Produces: metricas full-path de 1.000.000 no produtor, `EventLoadResult.Count` e cache, alem de pagina, contagem e busca.

- [ ] **Step 1: Construir harness descartavel**

O produtor deve repetir o corpus EVTX valido ate exatamente 1.000.000 de registros, passando cada registro pelo `EvtxReader` e pelo mesmo `EventLoadService`/`EventCache` usados pelo aplicativo.

- [ ] **Step 2: Executar e medir**

Registrar tempo total, eventos/s, working set, managed heap, tamanho SQLite, primeira pagina, contagem e busca textual.

- [ ] **Step 3: Remover artefatos**

Excluir o banco e remover definitivamente o diretorio temporario pelo caminho
absoluto exato, depois de validar que o alvo e o diretorio exclusivo do harness
e nao e link. Nenhum teste ou dado gerado entra no repositorio.

### Task 5: Registrar evidencia do benchmark

**Files:**
- Modify: `docs/REMOTE/requisitos.md`
- Modify: `RECOVERY_BACKLOG.md`

**Interfaces:**
- Consumes: metricas verificadas no relatorio externo da Task 4.
- Produces: requisito RNF-02 e backlog alinhados a medicao full-path real.

- [ ] **Step 1: Substituir a evidencia sintetica**

Registrar exatamente 1.000.000 de registros no produtor,
`EventLoadResult.Count` e `EventCache.Count`, passando por `EvtxReader`,
`EventLoadService` e `EventCache`: 738.9427759 s, 1,353.284764 eventos/s,
working set de 65.012 MiB, heap de 11.021 MiB, pagina em 4.5769 ms, contagem
em 186.1165 ms e cache de 1.918 GiB.

- [ ] **Step 2: Registrar riscos medidos**

Documentar busca textual em 4.0259028 s, alocacao acumulada de 28.642 GiB,
rodada single-shot, callbacks no-op, `previousLoad` ja concluido e
`CancellationToken.None`, sem transformar risco residual em afirmacao de
falha.

- [ ] **Step 3: Commit atomico**

Validar Markdown, diff e consistencia com o relatorio antes do commit.

### Task 6: Publicar o historico limpo

**Files:**
- Modify only remote refs after authentication: `main` and 14 tags.

- [ ] **Step 1: Descobrir autenticacao existente sem expor segredo**

Verificar GCM, SSH agent, chaves SSH e `glab`, usando consultas nao interativas.

- [ ] **Step 2: Publicar com protecao**

Somente com autenticacao valida, usar force-with-lease para `main` e publicar as 14 tags reescritas. Nao alterar outras refs.

- [ ] **Step 3: Verificar**

Comparar os OIDs locais e remotos e confirmar que nenhum objeto `dist/**` permanece alcancavel pelas refs publicadas.
