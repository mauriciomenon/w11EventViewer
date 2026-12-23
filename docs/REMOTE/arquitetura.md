# Arquitetura - w11EventViewer

## Visao geral

Aplicacao desktop Windows (WPF) com leitura nativa, cache SQLite e apresentacao WPF.

```
+---------------------------------------------------+
|  App (WPF) - EvtxViewer.App                       |
|  MainWindow.xaml e ViewModels                     |
+--------------------------+------------------------+
                           | (data binding / commands)
+--------------------------v------------------------+
|  Apresentacao - ViewModels                        |
|  MainViewModel: estado, geracoes e dispatcher     |
+--------------------------+------------------------+
                           |
+--------------------------v------------------------+
|  Services                                         |
|  carga, consulta e export cancelaveis              |
+--------------------------+------------------------+
                           | (EventRecord DTOs)
+--------------------------v------------------------+
|  Storage - SQLite                                 |
|  staging, publicacao atomica, filtros e paginas   |
+--------------------------+------------------------+
                           |
+--------------------------v------------------------+
|  Core e Reader                                    |
|  EvtxReader (wevtapi P/Invoke)                    |
|  EventRecord, EventLevel, EventFilter             |
|  ExportService (CSV, JSON)                        |
+---------------------------------------------------+
```

## Camadas

As pastas de `src/EvtxViewer` sao as camadas, nesta ordem: Views -> ViewModels -> Services -> Storage -> Core -> Models.
Uma camada nao importa a que esta acima dela, e so Views e ViewModels usam WPF. Tudo compila num assembly so,
entao quem barra a quebra e o teste `LayerRulesTests`, que le os fontes.

### Core (EvtxCore)

Logica de modelos, filtros, parse de XML e exportacao sem dependencia de UI.

- `Models/EventRecord.cs` - DTO completo do evento, incluindo campos nativos, mensagem e XML.
- `Models/EventLevel.cs` - enum Critical/Error/Warning/Information/Verbose + mapa de valores numericos do Windows.
- `Core/EventFilter.cs` - predicados combinaveis: busca textual, levels, provider, ID e intervalo de datas.
- `Core/ExportService.cs` - ToCsv (escape RFC4180), ToJson (System.Text.Json indentado).

### Reader (EvtxReader)

Windows-specific via P/Invoke.

- `Native/NativeWevtapi.cs` - assinaturas P/Invoke: EvtQuery, EvtNext, EvtRender, EvtFormatMessage, EvtOpenPublisherMetadata, EvtOpenChannelEnum, EvtNextChannelPath, EvtClose. Constantes.
- `EvtxReader.cs` - leitura streaming em lotes de 256. Fecha todos os handles em cancelamento/erro e reutiliza metadata de cada provider durante a carga.
  Cada lote e decodificado em paralelo (ate 8 trabalhadores, um processador fica livre), com os handles de metadata de cada provider divididos entre os trabalhadores (um handle serve um trabalhador por vez; abrir metadata nao escala entre threads); o resultado entra pelo indice do lote, o que mantem a ordem do arquivo. So a thread do leitor chama `EvtNext` e fecha handles.
  Registro com XML ilegivel fica fora da carga; ao fim da leitura, o leitor passa a quantidade ao `warn` do construtor (no aplicativo, o painel de log).
  Evento fica sem mensagem quando o provider nao tem metadata nesta maquina ou quando `EvtFormatMessage` nao acha o texto; com erro 15029, 15030 ou 15031 (marcador sem valor) a API ainda entrega o texto, e o leitor o usa.
  `EvtxReadException.ErrorCode` leva o codigo Win32 da falha; a oferta de elevacao usa `IsAccessDenied` (codigo 5), nao o texto da mensagem, que muda com o idioma do Windows.
- `EventAnalysisSignal.cs` - sinal agregado (log, provider, EventID, nivel, hora, contagem) que o Storage devolve e o Services classifica. Fica no Core para o Storage nao referenciar Services.

### Medicao (EvtxSmokeTest)

- Sem argumentos: enumera os canais locais.
- `bench <fonte>`: tempo de leitura, carga completa no SQLite, tamanho do cache, consulta, busca textual e analise.
- `checksum <fonte>`: SHA-256 de todos os campos de todos os eventos, em ordem, e a quantidade de eventos sem mensagem. Mudanca no leitor so entra se o checksum da mesma fonte ficar igual.

### Storage (EventCache)

- Cada carga escreve em uma geracao de staging.
- Apenas `CompleteLoad` publica a geracao para cache-hit.
- Cargas canceladas ou substituidas nao contaminam a geracao publicada.
- Staging usa owner, heartbeat e lease de 6 horas; manutencao a cada 30 minutos remove abandono expirado.
- Leituras usam conexoes dedicadas, snapshot WAL e cancelamento nativo do SQLite; toda leitura passa por `LoadRead` (conexao, transacao, carga conferida e comando com o filtro).
- `ClearCompletedLoads` (menu Arquivo > Limpar cache) apaga as cargas concluidas, menos a que esta na tela, e devolve o espaco ao sistema; cargas em andamento ficam. O trabalho anda em passos (2.000 eventos, 2.048 paginas) com o lock do cache solto entre eles: a tela usa o mesmo lock ao abrir um log e espera um passo, nao a limpeza inteira.
- O filtro em SQL (`EventCacheQuery`) e o filtro em memoria (`EventQuerySpec.Matches`) sao comparados caso a caso em `EventCacheQueryParityTests`.
- Contagem, filtros, EventIDs, paginacao e exportacao usam a mesma consulta sobre a carga completa.
- Arquivos usam tamanho e data de modificacao como versao de origem; canais ao vivo sempre sao relidos.
- A chave de arquivo e `file:<caminho-canonico>`; a de canal local e `local:<maquina>:channel:<canal>`.
  Todas as consultas usam `load_key` e `generation`, sem cruzar fontes.

### Services

- `EventLoadService.cs` - le e grava ao mesmo tempo, fora do thread da UI: o leitor enche um canal limitado a 4 lotes de 1000 e o servico grava cada lote, publica progresso e aborta staging incompleto. A carga so termina, ou e descartada, depois que o leitor para.
- `EventQueryService.cs` - pagina e agrega EventIDs sobre uma unica carga e filtro; o total filtrado e a soma dos grupos por EventID.
- `CachedEventExporter.cs` - enumera o resultado completo, formata CSV/JSON/XML e troca o arquivo temporario de forma atomica.
- `EventAnalysisService.cs` - agrega no SQLite por familia, produto, categoria, provider, EventId e hora sem materializar todos os eventos.
- `SecurityProductInventoryService.cs` - inventario complementar de antivirus e firewall pelo Windows Security Center, apenas para canal local.
- `MicrosoftDocumentationResolver.cs` - resolve documentacao Microsoft oficial por provider e EventId.
- `RuntimeDiagnostics.cs` - grava excecoes nao tratadas em `%LocalAppData%\w11EventViewer\runtime-errors.log`.
- `AnalysisSummaryExporter.cs` - grava um ZIP temporario com cinco CSVs e publica somente apos fechar o arquivo.
- `TemporaryExportFile.cs` - arquivo temporario ao lado do destino, usado pelos dois exportadores; a troca pelo destino e um `File.Move` com sobrescrita, e o que nao foi publicado e removido.
- Escopo da analise: em "Filtro atual" a analise aplica so o filtro manual e o minimo de ocorrencias, nao a selecao feita na propria analise, para as alternativas nao sumirem depois de um clique.

### App (EvtxViewer)

WPF, MVVM sem framework.

- `App.xaml(.cs)` - startup, DI basica (se necessario) ou instanciacao direta.
- `ViewModels/ViewModelBase.cs` - INotifyPropertyChanged.
- `ViewModels/RelayCommand.cs` - ICommand (~20 linhas).
- `ViewModels/LogTreeFactory.cs` - configuracao da arvore e filtros predefinidos.
- `ViewModels/ViewStateModels.cs` - estado simples usado pelos bindings da tela.
- `ViewModels/MainViewModel.cs` - mantem estado visual, geracoes cancelaveis e despacho para services.
- `ViewModels/IEventDialogs.cs` - dialogos que o ViewModel pede (abrir, salvar, confirmar, sobre); `Views/EventDialogs.cs` mostra as janelas.
- `ViewModels/EventAnalysisViewModel.cs` - fila da ultima solicitacao, cancelamento SQLite e publicacao da analise antes do inventario local lento.
- `Views/MainWindow.xaml` - layout DockPanel + GridSplitter.

## Fluxo de dados (abrir -> filtrar -> ver)

1. Usuario clica Abrir -> OpenFileDialog (.evtx).
2. `EvtxReader.Read(path, token)` roda fora da UI e entrega lotes ao cache.
3. O cache grava uma geracao de staging e publica apenas uma carga completa.
4. O filtro SQL calcula total, contagem por ID e primeira pagina sobre toda a geracao.
5. A UI recebe no maximo 300 registros por pagina e busca as proximas ao rolar.
6. Exportacao enumera o resultado completo fora da UI e troca o arquivo temporario de forma atomica.
7. Selecionar linha popula a caixa direita com os campos ja persistidos.

## Analise inteligente

`AnalysisProfileCatalog` e a fonte unica para os presets, a navegacao e a classificacao.
O catalogo contem familias de sistema, disco, rede, atualizacao, aplicacao, servicos,
licenciamento, antivirus e firewall. Regras exatas exigem canal, provider e EventId;
produtos sem IDs oficiais usam somente provider e termos textuais marcados como tal.

A aba `Analise` compartilha o mesmo `EventQuerySpec` da aba `Filtros`. O usuario pode
escolher carga completa ou filtro atual, refinar por familia/produto/categoria e
reiniciar pelo mesmo caminho de limpeza da tela principal. A arvore `Protecao detectada`
e preenchida somente por evidencia de providers, canais e eventos do `CacheLoad` ativo.
O inventario do Windows Security Center aparece em secao separada, somente em canal local,
e nunca cria evidencia para EVTX. Um no so vira filtro quando ha eventos e evidencia em
canal registrado; isso evita chutar fabricante ou canal inexistente.

O Windows Security Center pode estar indisponivel em Windows Server, edicoes antigas ou
ambientes sem o servico. EVTX offline pode nao conter eventos de um produto instalado.
Nesses casos o aplicativo nao completa os dados com a maquina que abriu o programa.

## Filtros suportados

- Por ID: exato ou lista (ex: 7103).
- Por severidade: multi-selecao (Critical/Error/Warning/Information/Verbose).
- Por source/provider: lista textual separada por virgula ou ponto e virgula.
- Busca textual: mensagem + XML.
- Combinaveis: AND de todos os ativos.

## Estrutura de arquivos

```
w11EventViewer/
├── w11EventViewer.sln
├── src/EvtxViewer/
│   ├── EvtxViewer.csproj          (net10.0-windows, UseWPF)
│   ├── App.xaml / App.xaml.cs
│   ├── Models/
│   │   ├── EventRecord.cs
│   │   └── EventLevel.cs
│   ├── Core/
│   │   ├── Native/NativeWevtapi.cs
│   │   ├── EvtxReader.cs
│   │   ├── EventFilter.cs
│   │   └── ExportService.cs
│   ├── Storage/
│   │   ├── EventCache.cs
│   │   ├── EventCacheQuery.cs
│   │   └── EventCacheLocation.cs
│   ├── Services/
│   │   ├── EventLoadService.cs
│   │   ├── EventQueryService.cs
│   │   ├── CachedEventExporter.cs
│   │   └── TemporaryExportFile.cs
│   ├── ViewModels/
│   │   ├── ViewModelBase.cs
│   │   ├── RelayCommand.cs
│   │   ├── LogTreeFactory.cs
│   │   ├── ViewStateModels.cs
│   │   └── MainViewModel.cs
│   ├── Views/
│   │   ├── MainWindow.xaml / MainWindow.xaml.cs
│   │   └── FiltersHelpWindow.xaml / FiltersHelpWindow.xaml.cs
└── tests/EvtxViewer.Tests/
    ├── EvtxViewer.Tests.csproj
    ├── EventFilterTests.cs
    ├── EventLevelTests.cs
    └── ExportServiceTests.cs
```

## Layout da tela (referencia)

```
+------------------------------------------------------------------+
| [Abrir .evtx]  [Exportar CSV]  [Exportar JSON]  Colunas: [v] [v] |
+--------------------------------+---------------------------------+
| Filtros:                       |  Detalhes do evento             |
| Buscar: [____________]         |  +-Amigavel-XML-+               |
| Level:  [Todos v]              |  | Log: Application    |        |
| Source: [__________]           |  | Provider: Micro... |        |
| ID:     [____] [aplicar]       |  | Time: 2026-07-24   |        |
| --------------------------------|  | Level: Error        |        |
| | # | Time | Src | ID | Lvl |   |  | Mensagem:          |        |
| | 1 | ... | ... | .. | ..  | <- |  | <evento selecionado>|      |
| | 2 | ... | ... | .. | ..  |    |  | EventData:         |        |
| | 3 | ... | ... | .. | ..  |    |  | ImagePath: C:\...  |        |
| DataGrid virtualizado           |  +--------------------+        |
+--------------------------------+---------------------------------+
| 1500 de 1.250.000 eventos  |  Filtro: ID=7103 AND Level=Error  |
+------------------------------------------------------------------+
```
