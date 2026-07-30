# smin_event_viewer

Leitor de arquivos .evtx do Windows (Windows Event Log) com interface grafica para analise forense e administrativa. Le eventos do Windows 10, 11 e Server 2012 ate versoes recentes.

## Estado

Aplicacao funcional. A versao atual e definida em `src/EvtxViewer/EvtxViewer.csproj`.
Consulte `docs/REMOTE/` para decisoes tecnicas e arquitetura.

## Escopo

- Leitura de arquivos .evtx locais (Win10/11/Server 2012+)
- Listagem em tabela (DataGrid) com colunas selecionaveis e ordenacao crescente/decrescente
- Caixa de detalhes a direita com abas Amigavel e XML
- Busca e filtro por coluna (ID, severidade, source, busca textual)
- Contagem de eventos filtrados vs totais
- Cache SQLite transacional com paginacao e filtros sobre a carga completa
- Exportacao do resultado completo para CSV, JSON e XML
- Aba Analise com contagem por familia, categoria, provider, EventId e hora
- Evidencia de antivirus e Firewall Windows inferida do log ativo; inventario do Windows Security Center apenas em canais locais
- Fonte e host ativos visiveis na barra e no titulo; um arquivo EVTX por janela para evitar mistura de contexto
- Arrastar um unico EVTX pede confirmacao para abrir nesta janela ou em outra
- Botao de documentacao Microsoft no detalhe do evento
- Exportacao de resumo da analise em ZIP com cinco CSVs
- Leitura dos canais locais do Windows

## Plataforma

Runtime Windows-only (wevtapi.dll + WPF). Justificativa em `docs/REMOTE/decisoes-tecnicas.md`.

## Requisitos

- Windows 10/11 ou Server 2012+
- .NET SDK 10 (`dotnet --version`)

## Toolchain

| Ferramenta | Versao | Uso |
|---|---|---|
| .NET SDK | 10.0.302 | compilacao/runtime |
| dotnet-format | 11.0 | linter/formatter C# |
| dotnet-outdated-tool | 4.8.1 | auditoria de dependencias |
| semgrep | 1.171.x | SAST multi-linguagem |
| gitleaks | 8.30.x | deteccao de segredos em git |
| detect-secrets | 1.5.x | deteccao de segredos em codigo |
| glab | 1.109.x | CLI GitLab |

## Estrutura

```
smin_event_viewer/
├── README.md                 (este arquivo)
├── docs/LOCAL/               (rascunhos, NAO versionado - ver .gitignore)
├── docs/REMOTE/              (documentacao tecnica que sobe para o GitLab)
├── src/                      (aplicacao e smoke test)
├── tests/                    (testes automatizados existentes)
└── RECOVERY_BACKLOG.md       (itens nao-bloqueantes)
```

## Quickstart

```
dotnet build smin_event_viewer.sln -c Release
dotnet test smin_event_viewer.sln -c Release
dotnet run --project src/EvtxViewer/EvtxViewer.csproj
dotnet run --project src/EvtxSmokeTest/EvtxSmokeTest.csproj
dotnet list smin_event_viewer.sln package --vulnerable --include-transitive
```

Validacoes adicionais de cache, concorrencia e cancelamento podem ser executadas
por harness externo, sem adicionar arquivos de teste ao repositorio. O resultado e
registrado no relatorio da rodada.

Para executar pelo codigo-fonte:

```powershell
dotnet run --project src/EvtxViewer/EvtxViewer.csproj
```

Para abrir um arquivo pela linha de comando (um arquivo por janela):

```powershell
dotnet run --project src/EvtxViewer/EvtxViewer.csproj -- C:\Logs\arquivo.evtx
```

Para gerar o executavel standalone:

```powershell
.\build.bat win-x64
.\build.bat win-arm64
```

`dotnet run` executa o codigo-fonte. `build.bat` gera o standalone em
`dist\smin_event_viewer-v<versao>-<rid>.exe`. O script le a versao diretamente de
`src/EvtxViewer/EvtxViewer.csproj`. A pasta `dist/` e artefato local de build e nao
deve ser versionada.
