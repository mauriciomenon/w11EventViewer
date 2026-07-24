# Arquitetura - smin_event_viewer

## Visao geral

Aplicacao desktop Windows (WPF) em 3 camadas isoladas. A camada Core e pura (testavel em qualquer ambiente); a camada de leitura .evtx usa P/Invoke Win32; a camada App e WPF.

```
+---------------------------------------------------+
|  App (WPF) - EvtxViewer.App                       |
|  MainWindow.xaml, ViewModels, Services            |
+--------------------------+------------------------+
                           | (data binding / commands)
+--------------------------v------------------------+
|  Apresentacao - ViewModels                        |
|  MainViewModel: filtros, sorting, selecao         |
|  Colecao virtual com ICollectionView              |
+--------------------------+------------------------+
                           | (EventRecord DTOs)
+--------------------------v------------------------+
|  Core - EvtxCore                                  |
|  EvtxReader (wevtapi P/Invoke)                    |
|  EventRecord, EventLevel, EventFilter             |
|  ExportService (CSV, JSON)                        |
+---------------------------------------------------+
```

## Camadas

### Core (EvtxCore)

Pura, sem dependencias de Windows/UI. Testavel em qualquer lugar.

- `Models/EventRecord.cs` - DTO: RecordId, TimeCreated, Id, LevelDisplayName, ProviderName, MachineName, Message (lazy), Xml (lazy), Properties.
- `Models/EventLevel.cs` - enum Critical/Error/Warning/Information/Verbose + mapa de valores numericos do Windows.
- `Filtering/EventFilter.cs` - predicados combinaveis: busca textual, levels, providerName, id, intervalo de datas. Retorna (matched, total).
- `Export/ExportService.cs` - ToCsv (escape RFC4180), ToJson (System.Text.Json indentado).

### Reader (EvtxReader)

Windows-specific via P/Invoke.

- `Native/NativeWevtapi.cs` - assinaturas P/Invoke: EvtQuery, EvtNext, EvtFormatMessage, EvtRender, EvtClose, EvtSeek. Constantes.
- `EvtxReader.cs` - QueryAll(path, cancelToken): EvtQuery cria cursor, EvtNext pagina (batch=512) em Task.Run. Render XML + format message por evento (lazy via closure). Pula eventos individuais corrompidos sem abortar lote.

### App (EvtxViewer)

WPF, MVVM sem framework.

- `App.xaml(.cs)` - startup, DI basica (se necessario) ou instanciacao direta.
- `ViewModels/ViewModelBase.cs` - INotifyPropertyChanged.
- `ViewModels/RelayCommand.cs` - ICommand (~20 linhas).
- `ViewModels/MainViewModel.cs` - ObservableCollection<EventRecord>, ICollectionView com Filter+Sort, propriedades de contagem, comandos.
- `Views/MainWindow.xaml` - layout DockPanel + GridSplitter.
- `Controls/ColumnPickerPopup.xaml` - checklist de colunas visiveis.
- `Services/DialogService.cs` - wrappers de OpenFileDialog/SaveFileDialog.

## Fluxo de dados (abrir -> filtrar -> ver)

1. Usuario clica Abrir -> OpenFileDialog (.evtx).
2. `EvtxReader.QueryAll(path, token)` roda em `Task.Run` (UI nao trava).
3. Eventos entram em `ObservableCollection`; status bar mostra progresso.
4. Cada EventRecord e lazy em Message/Xml - so renderiza quando linha e selecionada.
5. `ICollectionView.Filter` aplica predicado -> DataGrid mostra apenas matching.
6. Status bar atualiza contagem filtrada vs total.
7. Clique no header de coluna -> toggle sort asc/desc (ordem estavel).
8. Selecionar linha -> SelectedEvent populado -> caixa direita (abas) populada sob demanda.

## Filtros suportados

- Por ID: exato ou lista (ex: 7103).
- Por severidade: multi-selecao (Critical/Error/Warning/Information/Verbose).
- Por source/provider: texto livre com autocomplete.
- Busca textual: mensagem + XML.
- Combinaveis: AND de todos os ativos.

## Estrutura de arquivos

```
smin_event_viewer/
├── EvtxViewer.sln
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
│   ├── ViewModels/
│   │   ├── ViewModelBase.cs
│   │   ├── RelayCommand.cs
│   │   └── MainViewModel.cs
│   ├── Views/
│   │   ├── MainWindow.xaml
│   │   └── MainWindow.xaml.cs
│   ├── Controls/
│   │   └── ColumnPickerPopup.xaml
│   └── Services/
│       └── DialogService.cs
└── tests/EvtxViewer.Tests/
    ├── EvtxViewer.Tests.csproj
    ├── EventFilterTests.cs
    ├── ExportServiceTests.cs
    └── EvtxReaderIntegrationTests.cs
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
