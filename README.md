# smin_event_viewer

Leitor de arquivos .evtx do Windows (Windows Event Log) com interface grafica para analise forense e administrativa. Le eventos do Windows 10, 11 e Server 2012 ate versoes recentes.

## Estado

Em planejamento/estruturacao. Consulte `docs/REMOTE/` para decisoes tecnicas e arquitetura.

## Escopo

- Leitura de arquivos .evtx locais (Win10/11/Server 2012+)
- Listagem em tabela (DataGrid) com colunas selecionaveis e ordenacao crescente/decrescente
- Caixa de detalhes a direita com abas Amigavel e XML
- Busca e filtro por coluna (ID, severidade, source, busca textual)
- Contagem de eventos filtrados vs totais
- Exportacao para CSV e JSON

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
├── src/                      (codigo fonte - proxima slice)
├── tests/                    (testes - proxima slice)
└── RECOVERY_BACKLOG.md       (itens nao-bloqueantes)
```

## Quickstart

Apos o codigo ser implementado:

```
cd src/EvtxViewer
dotnet build
dotnet run
```

Para validacao completa por ciclo, veja `docs/LOCAL/working-agreement-dotnet.md`.
