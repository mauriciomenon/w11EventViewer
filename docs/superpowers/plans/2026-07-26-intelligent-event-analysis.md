# Intelligent Event Analysis Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Entregar descoberta automatica de produtos de seguranca, analise por familias e filtros compartilhados em uma nova aba WPF, preservando a navegacao atual e o desempenho para cargas de 1.000.000 de eventos.

**Architecture:** Um catalogo declarativo unico alimenta a arvore, a classificacao e os filtros estruturados. `EventAnalysisService` agrega no SQLite, `SecurityProductInventoryService` consulta o Windows Security Center quando suportado e `EventAnalysisViewModel` coordena somente estado de apresentacao, cancelamento e comandos. O `MainViewModel` recebe apenas pontos curtos de integracao.

**Tech Stack:** C# 14, .NET 10, WPF, Microsoft.Data.Sqlite, Windows Event Log API, Windows Security Center COM API, System.IO.Compression.

## Global Constraints

- Nao criar branch, worktree ou PR.
- Nao adicionar testes ao repositorio.
- Preservar Segoe UI, tamanhos, cores, botoes, margens, bordas e posicoes principais.
- Somente `Logs do Windows` inicia expandido.
- Nao adicionar pacote NuGet.
- Nao materializar a carga completa em memoria.
- Nao identificar fabricante apenas por Event ID.
- Nao inventar Event IDs ou transferir IDs entre produtos.
- Cada tarefa termina com validacao, revisao e commit atomico.
- Harnesses de comportamento ficam em diretorio temporario fora do repositorio e sao removidos apos uso.

---

### Task 1: Catalogo declarativo e arvore canonica

**Files:**
- Create: `src/EvtxViewer/Core/AnalysisProfileCatalog.cs`
- Create: `src/EvtxViewer/Core/AnalysisProfileModels.cs`
- Modify: `src/EvtxViewer/ViewModels/LogTreeFactory.cs`
- Modify: `src/EvtxViewer/ViewModels/ViewStateModels.cs`

**Interfaces:**
- Produces:
  - `AnalysisProfileCatalog.Families`
  - `AnalysisProfileCatalog.Products`
  - `AnalysisProfileCatalog.Rules`
  - `AnalysisProfileCatalog.GetNavigationFamilies()`
  - `AnalysisProfileCatalog.MatchProduct(string)`
  - `AnalysisProfileCatalog.GetSelection(string)`
  - `AnalysisProfileCatalog.Validate()`
  - `LogNodeAction`
- Consumes: nenhum componente novo.

- [ ] **Step 1: Criar contratos de catalogo**

Criar tipos internos imutaveis:

```csharp
internal enum AnalysisConfidence
{
    Exact,
    Textual,
    Uncatalogued
}

internal sealed record AnalysisFamilyProfile(
    string Id,
    string DisplayName,
    int Order,
    bool AlwaysVisible);

internal sealed record AnalysisProductProfile(
    string Id,
    string DisplayName,
    IReadOnlyList<string> NameAliases);

internal sealed record AnalysisEventRule(
    string Id,
    string FamilyId,
    string CategoryId,
    string CategoryName,
    string DisplayName,
    string? ProductId,
    string ChannelName,
    IReadOnlyList<string> ProviderAliases,
    IReadOnlySet<int> EventIds,
    IReadOnlyList<string> MessageTerms,
    AnalysisConfidence Confidence,
    bool ShowInNavigation,
    string Description);

internal sealed record AnalysisPresetSelection(
    string Id,
    string DisplayName,
    IReadOnlyList<AnalysisEventRule> Rules);
```

- [ ] **Step 2: Transferir os presets existentes para o catalogo**

Mover os dados atuais de `LogTreeFactory` para regras declarativas, preservando
nomes, canais, IDs e descricoes. Criar familias para:

```text
security, system, disk, power, network, windows-update, application,
software, antivirus, firewall, gpo, performance, services, licensing
```

Manter cada lista de IDs atual exatamente uma vez no catalogo.

- [ ] **Step 3: Adicionar produtos e regras de protecao**

Adicionar aliases de produto:

```text
Microsoft Defender, Microsoft Antimalware, Microsoft Security Essentials,
Forefront Endpoint Protection, System Center Endpoint Protection,
Symantec, Norton, McAfee, Trellix, AVG, Avast, Kaspersky, ESET,
Bitdefender, Sophos, Trend Micro, F-Secure, Panda, Malwarebytes,
Webroot, CrowdStrike, SentinelOne
```

Adicionar regras exatas documentadas:

```text
Defender moderno:
  channel Microsoft-Windows-Windows Defender/Operational
  provider Microsoft-Windows-Windows Defender
  scan 1000-1002,2030-2031
  detection 1006-1015,1116-1119
  definitions 2000,2001,2004,2010-2013
  platform 2002-2007
  cloud 2020,2021,2050
  support 2040-2042
  health 1150,1151,3002,3007,5000,5001,5004,5007-5013
  expiration 5100,5101

Microsoft Antimalware legacy:
  channel System
  provider Microsoft Antimalware
  detection 1116-1119

Symantec Endpoint Protection:
  channel Application
  providers Symantec Antivirus, Symantec AntiVirus
  definitions 40,74,80
  sonar 73

Windows Firewall Security audit:
  channel Security
  provider Microsoft-Windows-Security-Auditing
  blocked 5031,5152,5153,5155,5157,5159
  allowed 5154,5156,5158
  service 5024,5025,5030
  failures 5027-5029,5032-5035,5037
  policy 4944-4954,4956-4958
  integration 6406,6408

Windows Firewall Operational:
  channel Microsoft-Windows-Windows Firewall With Advanced Security/Firewall
  provider Microsoft-Windows-Windows Firewall With Advanced Security
  operational 2002-2006,2008-2011,2032,2033,2043
```

Para produtos sem IDs oficiais, adicionar somente aliases e termos textuais
compartilhados nas categorias `license`, `definitions`, `update`, `load`,
`scan`, `detection`, `quarantine` e `support`. Marcar como `Textual`.

- [ ] **Step 4: Validar invariantes no startup**

`Validate()` deve rejeitar:

```text
IDs duplicados de familia/produto/regra
familia ou produto inexistente
regra de produto sem canal e sem provider
regra Exact sem EventIds
regra Textual sem MessageTerms
mais de 64 regras em uma unica selecao
termo vazio
```

Executar `Validate()` no construtor estatico do catalogo para falhar com
`InvalidOperationException` clara.

- [ ] **Step 5: Fazer a arvore consumir o catalogo**

`LogTreeFactory.Create()` mantem `Logs do Windows` e
`Logs de Aplicativos e Servicos` como infraestrutura. Os grupos de preset sao
gerados por `GetNavigationFamilies()`.

Alterar o helper:

```csharp
static LogNode Group(string name, bool expanded = false) =>
    new(name, isGroup: true) { IsExpanded = expanded };
```

Usar `expanded: true` somente em `Logs do Windows`. Adicionar grupo vazio e
recolhido `Protecao detectada`, identificado por
`LogNode.SystemKey == "detected-protection"`.

`LogNode` passa a transportar:

```csharp
public string? SystemKey { get; }
public LogNodeAction Action { get; }
internal AnalysisPresetSelection? Preset { get; }
```

O construtor que recebe `Preset` e interno para nao expor tipos internos em uma
API publica usada pelo XAML.

`LogNodeAction` possui `Group`, `LoadChannel`, `ApplyAnalysisSelection` e
`Informational`. Nao inferir comportamento por `IsDynamic`, por posicao ou pela
presenca acidental de um campo. Preservar expansao e selecao por `SystemKey`
durante atualizacoes dinamicas.

- [ ] **Step 6: Validar e revisar**

Executar:

```text
dotnet format smin_event_viewer.sln --verify-no-changes --no-restore
dotnet build smin_event_viewer.sln -c Release --no-restore
dotnet test tests/EvtxViewer.Tests/EvtxViewer.Tests.csproj -c Release --no-build --no-restore
```

Confirmar por reflexao em harness temporario que `Validate()` passa, IDs de
regra sao unicos e somente o primeiro root possui `IsExpanded=true`.

- [ ] **Step 7: Commit**

```text
git add src/EvtxViewer/Core/AnalysisProfileCatalog.cs \
        src/EvtxViewer/Core/AnalysisProfileModels.cs \
        src/EvtxViewer/ViewModels/LogTreeFactory.cs \
        src/EvtxViewer/ViewModels/ViewStateModels.cs
git commit -m "feat: add canonical event analysis catalog"
```

### Task 2: Filtro estruturado compartilhado

**Files:**
- Create: `src/EvtxViewer/Core/EventMatchClause.cs`
- Create: `src/EvtxViewer/Core/EventQuerySpec.cs`
- Modify: `src/EvtxViewer/Core/EventFilter.cs`
- Modify: `src/EvtxViewer/Storage/EventCacheQuery.cs`
- Modify: `src/EvtxViewer/Services/EventQueryService.cs`
- Modify: `src/EvtxViewer/Services/CachedEventExporter.cs`
- Modify: `src/EvtxViewer/Services/EventExportCoordinator.cs`
- Modify: `src/EvtxViewer/ViewModels/EventFilterViewModel.cs`
- Modify: `src/EvtxViewer/ViewModels/ViewStateModels.cs`

**Interfaces:**
- Consumes: `AnalysisPresetSelection`.
- Produces:
  - `EventQuerySpec`
  - `EventFilterViewModel.ApplyAnalysisSelection(...)`
  - `EventFilterViewModel.ClearAnalysisSelection()`
  - `EventFilterViewModel.HasAnalysisSelection`
  - `EventFilterViewModel.AnalysisChipText`

- [ ] **Step 1: Criar clausula OR-of-AND**

```csharp
public sealed record EventMatchClause
{
    public IReadOnlySet<string>? LogNames { get; init; }
    public IReadOnlySet<string>? Providers { get; init; }
    public IReadOnlySet<int>? EventIds { get; init; }
    public IReadOnlyList<string>? MessageTerms { get; init; }
}
```

Cada campo nao vazio usa OR internamente. Campos diferentes usam AND. As
clausulas de `EventQuerySpec.AnalysisClauses` usam OR entre si.

- [ ] **Step 2: Criar snapshot unico de consulta**

Criar um snapshot imutavel:

```csharp
public sealed record EventQuerySpec(
    EventFilter ManualFilter,
    int MinOccurrences,
    IReadOnlyList<EventMatchClause> AnalysisClauses,
    string AnalysisLabel);
```

`EventQuerySpec.Matches` aplica os campos manuais e exige que ao menos uma
clausula corresponda quando houver selecao. Termos procuram em provider,
mensagem e XML com `OrdinalIgnoreCase`. `Description` inclui
`AnalysisLabel`.

- [ ] **Step 3: Traduzir clausulas para SQL parametrizado**

`EventCacheQuery.BuildWhere` recebe `EventQuerySpec`. Adicionar `AppendAnyOf`.
Para cada clausula:

```text
(log_name IN (...) AND provider COLLATE ORDINAL_NOCASE IN (...)
 AND event_id IN (...) AND
 (contains_ordinal_nocase(message, term) OR contains_ordinal_nocase(xml, term)))
```

Omitir dimensoes vazias. Rejeitar clausula sem dimensao. Gerar nomes de
parametro por indice de clausula e indice de valor.

- [ ] **Step 4: Usar o mesmo snapshot em pagina, contagem e exportacao**

Atualizar `EventQueryService`, `EventCache`, `CachedEventExporter`,
`EventExportSnapshot` e `EventExportCoordinator` para receber o mesmo
`EventQuerySpec`. Nenhum caminho pode reconstruir um filtro parcial ou perder
as clausulas OR-of-AND.

- [ ] **Step 5: Compartilhar estado no EventFilterViewModel**

Guardar `AnalysisPresetSelection? _analysisSelection`. Converter as regras da
selecao em clausulas, agrupando IDs que compartilham canal/provider/termos.

Expor:

```csharp
public bool HasAnalysisSelection { get; }
public string AnalysisChipText { get; }
public ICommand ClearAnalysisSelectionCommand { get; }

internal void ApplyAnalysisSelection(AnalysisPresetSelection selection);
internal void ClearAnalysisSelection();
internal EventFilter BuildManualFilter();
internal EventQuerySpec BuildQuerySpec();
```

`BuildQuerySpec()` captura filtro manual, `MinOccurrences`, clausulas e rotulo.
`Clear()` e `Recomecar filtros` limpam ambos. Snapshot/undo inclui o ID da
selecao.

- [ ] **Step 6: Harness externo**

Em projeto temporario fora do repo, compilar os arquivos Core e verificar:

```text
mesmo ID em providers diferentes nao colide
duas clausulas funcionam como OR
provider + ID funciona como AND
termos sao case-insensitive
limpar selecao remove chip e AnalysisClauses
descricao mostra AnalysisLabel
pagina, contagem e exportacao retornam o mesmo conjunto
```

Remover o harness e confirmar nenhum arquivo novo no repositorio.

- [ ] **Step 7: Validar, revisar e commit**

Repetir format, build e 50 testes existentes. Rodar Semgrep nos cinco arquivos.

```text
git add src/EvtxViewer/Core/EventMatchClause.cs \
        src/EvtxViewer/Core/EventQuerySpec.cs \
        src/EvtxViewer/Core/EventFilter.cs \
        src/EvtxViewer/Storage/EventCacheQuery.cs \
        src/EvtxViewer/Services/EventQueryService.cs \
        src/EvtxViewer/Services/CachedEventExporter.cs \
        src/EvtxViewer/Services/EventExportCoordinator.cs \
        src/EvtxViewer/ViewModels/EventFilterViewModel.cs \
        src/EvtxViewer/ViewModels/ViewStateModels.cs
git commit -m "feat: add shared structured analysis filters"
```

### Task 3: Agregacao SQLite e classificacao

**Files:**
- Create: `src/EvtxViewer/Services/EventAnalysisService.cs`
- Create: `src/EvtxViewer/Services/EventAnalysisModels.cs`
- Modify: `src/EvtxViewer/Storage/EventCache.cs`

**Interfaces:**
- Consumes: `AnalysisProfileCatalog`, `EventQuerySpec`, `CacheLoad`.
- Produces:
  - `EventCache.AggregateAnalysisSignals(...)`
  - `EventAnalysisService.AnalyzeAsync(...)`
  - `EventAnalysisResult`
  - `AnalysisScope.FullLoad`
  - `AnalysisScope.CurrentFilter`

- [ ] **Step 1: Criar modelos de agregado**

```csharp
internal enum AnalysisScope
{
    FullLoad,
    CurrentFilter
}

internal sealed record EventAnalysisSignal(
    string LogName,
    string Provider,
    int EventId,
    byte Level,
    int Hour,
    int Count);

internal sealed record AnalysisCount(
    string Id,
    string DisplayName,
    int Count,
    AnalysisPresetSelection? Selection);

internal sealed record EventAnalysisResult(
    int TotalCount,
    int ScopedCount,
    IReadOnlyList<AnalysisCount> Families,
    IReadOnlyList<AnalysisCount> Products,
    IReadOnlyList<AnalysisCount> Categories,
    IReadOnlyList<AnalysisCount> Providers,
    IReadOnlyList<AnalysisCount> EventIds,
    IReadOnlyList<AnalysisCount> Hours);
```

- [ ] **Step 2: Implementar uma consulta agregada**

`AggregateAnalysisSignals` usa `EventCacheQuery.BuildWhere` e executa:

```sql
SELECT log_name,
       provider,
       event_id,
       level,
       CAST(strftime('%H', time_created) AS INTEGER) AS hour,
       COUNT(*) AS quantity
FROM events
WHERE {where}
GROUP BY log_name, provider, event_id, level, hour
ORDER BY quantity DESC
```

Usar conexao de leitura, transacao deferred, `QueryCancellation` e
`TranslateCancellation` iguais aos outros metodos. Nenhum `EventRecord` e
materializado.

Semantica de escopo:

```text
FullLoad -> filtro vazio, MinOccurrences zero
CurrentFilter -> somente ManualFilter + MinOccurrences
AnalysisClauses -> nunca restringem os facets do painel
```

Executar somente contra `CompleteLoad` publicado. Registrar
`EXPLAIN QUERY PLAN` no harness. Nao adicionar indice ou tabela materializada
sem evidencia do benchmark.

- [ ] **Step 3: Classificar sinais em memoria**

Para cada sinal:

1. Casar canal.
2. Casar provider observado contra aliases.
3. Casar Event ID quando a regra possuir IDs.
4. Somar familia, produto e categoria.
5. Se produto for reconhecido mas nenhum ID casar, somar `Eventos gerais`.
6. Nunca atribuir fabricante por ID isolado.

Construir selecoes somente a partir de regras que tiveram contagem positiva.

- [ ] **Step 4: Classificar fallback textual de forma limitada**

Para produto reconhecido sem catalogo oficial completo, executar contagens
adicionais somente para o provider observado e somente para as oito categorias
textuais. Cada consulta usa provider exato, canal observado e termos
parametrizados. Cancelar entre consultas.

Nao executar fallback textual para provider nao reconhecido.

- [ ] **Step 5: Calcular top lists e serie horaria**

Limites:

```text
familias: todas com count > 0
produtos: todos com evidencia
categorias: todas com count > 0
providers: top 10
Event IDs: top 15
horas: exatamente 24 buckets, preenchendo zero
```

Percentuais sao calculados no view model, nao no storage.

- [ ] **Step 6: Validar e medir**

Harness externo com SQLite temporario deve confirmar:

```text
Defender 2001 -> definitions
Defender 1116 -> detection
Microsoft Antimalware 1116 -> legacy detection
Symantec 40 -> definitions
Security Auditing 5157 -> firewall blocked
outro provider 5157 -> nao vira Defender nem Symantec
provider McAfee + mensagem update -> textual update
24 horas sempre retornadas
```

Medir consulta sobre 1.000.000 de linhas sinteticas no cache. Registrar tempo,
working set e numero de sinais; nao aceitar materializacao proxima de 1M
objetos.

Metas:

```text
dispatcher sem bloqueio maior que 100 ms
cancelamento observado em ate 500 ms
analise fria em ate 10 s
repeticao quente em ate 5 s
```

- [ ] **Step 7: Validar, revisar e commit**

Repetir format, build, testes e Semgrep.

```text
git add src/EvtxViewer/Services/EventAnalysisService.cs \
        src/EvtxViewer/Services/EventAnalysisModels.cs \
        src/EvtxViewer/Storage/EventCache.cs
git commit -m "feat: aggregate and classify event analysis"
```

### Task 4: Inventario vivo do Windows Security Center

**Files:**
- Create: `src/EvtxViewer/Core/Native/WindowsSecurityCenterInterop.cs`
- Create: `src/EvtxViewer/Services/SecurityProductInventoryService.cs`
- Create: `src/EvtxViewer/Services/SecurityProductModels.cs`

**Interfaces:**
- Produces:
  - `SecurityProductInventoryService.QueryAsync(...)`
  - `SecurityProductInfo`
  - `SecurityProductKind.Antivirus`
  - `SecurityProductKind.Firewall`
- Consumes: Windows Security Center COM API.

- [ ] **Step 1: Definir interop COM minimo**

Usar os GUIDs do Windows SDK:

```csharp
[ComImport]
[Guid("17072F7B-9ABE-4A74-A261-1EB76B55107A")]
internal sealed class WscProductListCom;

[ComImport]
[Guid("722A338C-6E8E-4E72-AC27-1417FB0C81C2")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IWscProductList
{
    [DispId(1)]
    void Initialize(uint provider);

    [DispId(2)]
    int Count { get; }

    [DispId(3)]
    IWscProduct this[uint index] { get; }
}

[ComImport]
[Guid("8C38232E-3A45-4A27-92B0-1A16A975F669")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IWscProduct
{
    [DispId(1)]
    string ProductName { get; }

    [DispId(2)]
    WscProductState ProductState { get; }

    [DispId(3)]
    WscSignatureStatus SignatureStatus { get; }

    [DispId(4)]
    string RemediationPath { get; }

    [DispId(5)]
    string ProductStateTimestamp { get; }

    [DispId(6)]
    string ProductGuid { get; }

    [DispId(7)]
    bool ProductIsDefault { get; }
}
```

Aplicar `MarshalAs(UnmanagedType.BStr)` aos retornos string,
`MarshalAs(UnmanagedType.Interface)` ao item e
`MarshalAs(UnmanagedType.Bool)` a `ProductIsDefault`.

Constantes:

```text
WSC_SECURITY_PROVIDER_FIREWALL = 0x1
WSC_SECURITY_PROVIDER_ANTIVIRUS = 0x4
```

- [ ] **Step 2: Criar modelo seguro**

```csharp
internal enum SecurityProductKind { Antivirus, Firewall }
internal enum SecurityProductState { On, Off, Snoozed, Expired, Unknown }
internal enum SecuritySignatureState { UpToDate, OutOfDate, NotApplicable, Unknown }

internal sealed record SecurityProductInfo(
    SecurityProductKind Kind,
    string Name,
    string? ProfileId,
    SecurityProductState State,
    SecuritySignatureState Signature,
    string Timestamp,
    string RemediationPath,
    string ProductGuid,
    bool IsDefault);
```

Firewall sempre usa `NotApplicable` para assinatura.
Todo item retornado pelo WSC entra no resultado. Produto sem alias conhecido
mantem `ProfileId=null` e aparece como informativo; nunca recebe categoria ou
filtro inventado.

- [ ] **Step 3: Consultar antivirus e firewall separadamente**

Criar uma instancia `WscProductListCom` por provider. Liberar cada
`IWscProduct` e lista em `finally` com `Marshal.FinalReleaseComObject` quando
for objeto COM.

Tratar por bloco funcional:

```text
COM indisponivel / Windows Server -> lista vazia + mensagem de disponibilidade
produto individual invalido -> logar e continuar os demais
cancelamento -> interromper entre produtos e providers
```

Nao capturar `Exception` sem log/retorno coerente.

- [ ] **Step 4: Validar em Windows real**

Harness externo deve imprimir somente campos nao sensiveis:

```text
kind, name, state, signature, isDefault
```

Confirmar que Defender/Firewall retornados coincidem com Windows Security. Nao
imprimir caminho de remediacao ou GUID no log de validacao.

- [ ] **Step 5: Validar, revisar e commit**

Build x64 e arm64, format, testes existentes, Semgrep e smoke COM.

```text
git add src/EvtxViewer/Core/Native/WindowsSecurityCenterInterop.cs \
        src/EvtxViewer/Services/SecurityProductInventoryService.cs \
        src/EvtxViewer/Services/SecurityProductModels.cs
git commit -m "feat: discover installed security products"
```

### Task 5: View model de analise e integracao cancelavel

**Files:**
- Create: `src/EvtxViewer/ViewModels/EventAnalysisViewModel.cs`
- Create: `src/EvtxViewer/ViewModels/AnalysisViewStateModels.cs`
- Modify: `src/EvtxViewer/ViewModels/MainViewModel.cs`
- Modify: `src/EvtxViewer/ViewModels/LogTreeFactory.cs`
- Modify: `src/EvtxViewer/Views/MainWindow.xaml.cs`

**Interfaces:**
- Consumes: `EventAnalysisService`, `SecurityProductInventoryService`,
  `EventFilterViewModel`.
- Produces:
  - `MainViewModel.Analysis`
  - colecoes bindaveis de familias, produtos, categorias e barras
  - comandos de escopo, refinamento, limpeza e exportacao
  - atualizacao de `Protecao detectada`

- [ ] **Step 1: Criar modelos de apresentacao**

```csharp
public sealed class AnalysisItemViewModel
{
    internal AnalysisItemViewModel(
    string id,
    string displayName,
    int count,
    AnalysisPresetSelection? selection,
    ICommand selectCommand)
    {
        Id = id;
        DisplayName = displayName;
        Count = count;
        Selection = selection;
        SelectCommand = selectCommand;
    }

    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;
    public int Count { get; } = count;
    public string Display => $"{DisplayName} ({Count:N0})";
    public ICommand SelectCommand { get; } = selectCommand;
    internal AnalysisPresetSelection? Selection { get; }
}

public sealed class AnalysisBarViewModel
{
    internal AnalysisBarViewModel(string label, int count, double percent)
    {
        Label = label;
        Count = count;
        Percent = percent;
    }

    public string Label { get; }
    public int Count { get; }
    public double Percent { get; }
}
```

Adicionar view model de produto instalado com `StateDisplay`,
`SignatureDisplay` e `HasEvents`.

- [ ] **Step 2: Implementar lifecycle do EventAnalysisViewModel**

`EventAnalysisViewModel` e publico para binding WPF, com construtor e metodos de
coordenacao internos. Ele e o unico dono do CTS e da geracao de analise;
`EventAnalysisService` permanece stateless e apenas respeita o token. API:

```csharp
internal Task RefreshAsync(
    CacheLoad? load,
    EventQuerySpec currentQuery,
    IReadOnlyList<string> registeredChannels);

internal void Supersede();
internal void Clear();
public void Dispose();
```

Fluxo:

1. Cancelar consulta anterior.
2. Ignorar chamadas sem `_currentLoadComplete`; capturar carga completa, query,
   escopo e geracao.
3. Consultar inventario e analise fora da UI.
4. Aplicar resultado somente se geracao/CTS ainda forem atuais.
5. Atualizar colecoes em uma unica passagem no dispatcher.

- [ ] **Step 3: Implementar comandos compartilhados**

```text
UseFullLoadCommand
UseCurrentFilterCommand
SelectFamilyCommand
SelectProductCommand
SelectCategoryCommand
RestartFiltersCommand
ExportSummaryCommand
```

Selecao chama `Filters.ApplyAnalysisSelection`. `RestartFiltersCommand` chama
o mesmo caminho de limpeza completa da aba Filtros.

- [ ] **Step 4: Integrar ao MainViewModel sem reabsorver logica**

Adicionar:

```csharp
public EventAnalysisViewModel Analysis { get; }
```

Pontos de integracao:

```text
construtor: criar services e Analysis
carga iniciada/substituida: Analysis.Supersede()
carga completa publicada/cache-hit: TrackTask(Analysis.RefreshAsync(...))
query reset concluida: atualizar Analysis somente no escopo CurrentFilter
dispose: cancelar e aguardar a tarefa rastreada antes de cache.Dispose()
```

Nao adicionar catalogo, SQL, COM ou formatacao de relatorio ao
`MainViewModel`. Alvo: manter `MainViewModel.cs` abaixo de 950 linhas.

- [ ] **Step 5: Atualizar arvore detectada**

`EventAnalysisViewModel` publica uma lista de presets detectados. O
`MainViewModel` substitui apenas `Children` do node
`SystemKey=="detected-protection"`.

Regras:

```text
produto instalado sem evento -> node informativo, sem comando de filtro
canal dedicado registrado -> node carregavel
evidencia em Application/System/Security -> node carrega canal e aplica
  provider + IDs/termos
produto ausente -> nenhum node
```

Cada node usa `LogNodeAction`. Alterar `OnLogNodeSelected` para executar
explicitamente `Group`, `LoadChannel`, `ApplyAnalysisSelection` ou
`Informational`. Localizar grupos dinamicos por `SystemKey`; nao usar o
primeiro `IsDynamic`. Preservar expansao e selecao por chave.

- [ ] **Step 6: Harness de concorrencia e validacao**

Harness externo cobre:

```text
refresh A substituido por B nao altera UI
troca de escopo cancela consulta anterior
limpeza remove analise e campos manuais
produto instalado sem eventos nao cria filtro
somente produtos detectados criam nodes
dispose aguarda tarefas antes de cache
```

Repetir format, build, testes e Semgrep.

- [ ] **Step 7: Commit**

```text
git add src/EvtxViewer/ViewModels/EventAnalysisViewModel.cs \
        src/EvtxViewer/ViewModels/AnalysisViewStateModels.cs \
        src/EvtxViewer/ViewModels/MainViewModel.cs \
        src/EvtxViewer/ViewModels/LogTreeFactory.cs \
        src/EvtxViewer/Views/MainWindow.xaml.cs
git commit -m "feat: coordinate intelligent event analysis"
```

### Task 6: Aba WPF, graficos e exportacao de resumo

**Files:**
- Create: `src/EvtxViewer/Services/AnalysisSummaryExporter.cs`
- Modify: `src/EvtxViewer/Services/EventDialogService.cs`
- Modify: `src/EvtxViewer/Services/EventExportCoordinator.cs`
- Modify: `src/EvtxViewer/ViewModels/EventAnalysisViewModel.cs`
- Modify: `src/EvtxViewer/Views/MainWindow.xaml`
- Modify: `README.md`
- Modify: `docs/REMOTE/arquitetura.md`
- Modify: `docs/REMOTE/requisitos.md`

**Interfaces:**
- Consumes: `EventAnalysisResult`, `EventAnalysisViewModel`.
- Produces: aba `Analise`, graficos WPF e ZIP de resumo.

- [ ] **Step 1: Preservar a aba Filtros**

Substituir somente o `Border` superior da coluna central por um `TabControl`.
Mover o conteudo atual, sem alterar grids, margens ou controles, para
`TabItem Header="Filtros"`.

- [ ] **Step 2: Criar aba Analise com controles nativos**

Usar somente recursos ja existentes:

```text
Background #F7F7F7 / #F0F0F0
BorderBrush #CCC / #DDD
TextBlock, Border, Button, RadioButton, ItemsControl, ProgressBar, ScrollViewer
```

Layout compacto:

```text
linha 1: status vinculado + radio Carga completa/Filtro atual
linha 2: chip do filtro compartilhado + Recomecar
linha 3: produtos instalados/detectados
linha 4: familias e categorias encontradas
linha 5: quatro resumos
linha 6: tabs internas Top IDs / Providers / Por hora
linha 7: Exportar resumo
```

`ProgressBar Maximum="100"` e `Value="{Binding Percent}"` fornece barras
tematicas do sistema, sem cor customizada ou converter.

Limitar o `TabControl` a `MaxHeight="280"` e usar scroll interno. Listas usam
virtualizacao WPF para nao expandir a grid para baixo.

- [ ] **Step 3: Nao exibir opcoes vazias**

ItemsControls ligam somente colecoes filtradas pelo view model. Usar mensagens:

```text
Nenhum produto de seguranca detectado.
Produto instalado, sem eventos nesta carga.
Nenhuma categoria encontrada no escopo atual.
Analise indisponivel: carregue um log ou arquivo EVTX.
```

- [ ] **Step 4: Exportar ZIP atomico**

`EventDialogService.SelectAnalysisExport()` usa `SaveFileDialog` com
`DefaultExt=".zip"`.

Capturar `AnalysisExportSnapshot` imutavel com carga, escopo, filtro manual,
selecao de analise, timestamp e exatamente os agregados exibidos. Encaminhar a
operacao pelo `EventExportCoordinator`, mantendo um unico lifecycle e
cancelamento de exportacao.

`AnalysisSummaryExporter` cria:

```text
Resumo.csv
EventosPorId.csv
EventosPorProvider.csv
EventosPorHora.csv
EventosPorCategoria.csv
```

Escrever com UTF-8 sem BOM dentro de `ZipArchive`. Usar temporario no mesmo
diretorio e cancelar entre entradas. Depois de fechar o ZIP, usar
`File.Replace` se o destino existe ou `File.Move` se nao existe. Preservar o
destino anterior em falha/cancelamento e limpar somente o temporario em
`finally`, com log de falha.

- [ ] **Step 5: Corrigir README**

Quickstart PowerShell:

```powershell
.\build.bat win-x64
.\build.bat win-arm64
```

Explicar:

```text
dotnet run -> executa pelo codigo-fonte
build.bat -> gera standalone
saida -> dist\smin_event_viewer-v<versao>-<rid>.exe
```

- [ ] **Step 6: Atualizar arquitetura e requisitos**

Documentar catalogo, inventario WSC, analise SQLite, filtro compartilhado,
limites de Windows Server/EVTX offline e export ZIP.

- [ ] **Step 7: Validar visual e funcional**

Build standalone x64. Abrir aplicativo e capturar screenshot.

Confirmar:

```text
arvore/grid/detalhes nas mesmas colunas
aba Filtros visualmente igual
aba Analise usa mesma fonte e controles
somente Logs do Windows expandido
sem fabricante fixo ausente
troca de tabs nao move grid lateralmente
UI responde durante analise
ZIP abre e possui cinco CSVs
altura maxima de 280 px e scroll interno
1366x768 e 1920x1080 em 100% e 150% de escala
```

- [ ] **Step 8: Commit**

```text
git add src/EvtxViewer/Services/AnalysisSummaryExporter.cs \
        src/EvtxViewer/Services/EventDialogService.cs \
        src/EvtxViewer/Services/EventExportCoordinator.cs \
        src/EvtxViewer/ViewModels/EventAnalysisViewModel.cs \
        src/EvtxViewer/Views/MainWindow.xaml \
        README.md docs/REMOTE/arquitetura.md docs/REMOTE/requisitos.md
git commit -m "feat: add intelligent analysis workspace"
```

### Task 7: Verificacao final, desempenho e publicacao

**Files:**
- Modify when needed: `RECOVERY_BACKLOG.md`
- Create outside repository: `%TEMP%\smin-event-analysis-validation-20260726\*`

**Interfaces:**
- Consumes: implementacao completa.
- Produces: evidencia local, visual e remota.

- [ ] **Step 1: Rodar validacao completa**

```text
dotnet format smin_event_viewer.sln --verify-no-changes --no-restore
dotnet build smin_event_viewer.sln -c Release --no-restore
dotnet test tests/EvtxViewer.Tests/EvtxViewer.Tests.csproj -c Release --no-build --no-restore
dotnet list smin_event_viewer.sln package --vulnerable --include-transitive
semgrep
detect-secrets
trufflehog
git fsck --full --no-dangling
```

- [ ] **Step 2: Rodar matriz externa**

Executar todos os casos das Tasks 2-5 em harness descartavel. Registrar:

```text
casos aprovados/total
tempo de agregacao 1M
working set
heap gerenciado
tempo de cancelamento
numero maximo de sinais agregados
```

- [ ] **Step 3: Revisao de codigo em duas passagens**

Passagem 1:

```text
contrato da especificacao, descoberta automatica, cobertura de familias,
filtros compartilhados, ausencia de fabricantes fixos
```

Passagem 2:

```text
concorrencia, cancelamento, SQL parametrizado, COM release, export atomico,
desempenho e regressao visual
```

Corrigir Critical/Important, repetir checks afetados e criar commits atomicos.

- [ ] **Step 4: Atualizar backlog**

Registrar apenas limites reais restantes, incluindo:

```text
IWSCProductList sem suporte oficial em Windows Server
classificacao textual dependente da mensagem disponivel
ausencia de Event IDs oficiais para alguns fabricantes
auditoria de Firewall pode estar desativada
```

- [ ] **Step 5: Limpar artefatos**

Remover harness, bancos temporarios, `bin`, `obj` e `dist` gerados nesta rodada
por caminhos exatos. Confirmar `git status --short` limpo.

- [ ] **Step 6: Publicar**

Fazer push normal de `main`, verificar OID remoto e checks disponiveis. Nao
criar PR ou alterar protecao da branch.
