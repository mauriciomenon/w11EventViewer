# Requisitos - smin_event_viewer

## Funcionais

### RF-01 Leitura de .evtx
- O sistema deve ler arquivos .evtx locais do Windows.
- Compatibilidade: Windows 10, 11, Server 2012 ate versoes recentes.
- Deve lidar com logs em uso (dirty) e eventos individuais corrompidos sem abortar o lote.

### RF-02 Listagem principal (esquerda)
- Tabela com linhas representando eventos.
- Colunas padrao: numero (#), hora, source, ID, level.
- Colunas adicionais selecionaveis: computador, log, usuario, mensagem (preview truncado).
- Ordenacao crescente e decrescente por coluna (clique no header).

### RF-03 Caixa de detalhes (direita)
- Exibida ao selecionar uma linha.
- Aba "Amigavel": campos formatados + mensagem + EventData.
- Aba "XML": XML completo do evento em texto monoespacado.

### RF-04 Busca e filtro
- Busca textual (na mensagem e no XML).
- Filtro por ID (exato ou lista, ex: 7103).
- Filtro por severidade (Critical, Error, Warning, Information, VerVerbose; multi-selecao).
- Filtro por source/provider (texto livre; autocomplete registrado no backlog).
- Filtros combinaveis (AND).
- Botao limpar filtros.

### RF-05 Informacao de quantidade
- Status bar exibindo eventos filtrados vs totais (ex: "1500 de 1.250.000 eventos").
- Descricao do filtro ativo (ex: "Filtro: ID=7103 AND Level=Error").

### RF-06 Exportacao
- Exportar eventos filtrados para CSV (escape RFC4180).
- Exportar eventos filtrados para JSON (System.Text.Json, indentado).

### RF-07 Abrir arquivo
- Dialogo de selecao de arquivo (.evtx).
- Indicador de progresso para arquivos grandes.
- Botao cancelar durante carregamento longo.

## Nao-funcionais

### RNF-01 Plataforma
- Runtime Windows-only (wevtapi.dll + WPF).
- Justificativa: formato .evtx e API wevtapi sao intrinsecamente Windows.

### RNF-02 Desempenho
- Suportar arquivos com 1M+ eventos sem travar a UI.
- Virtualizacao de DataGrid (so instanciar linhas visiveis).
- Leitura streaming em lotes, cache em disco e paginacao da colecao visual.
- Validacao externa do caminho nativo com exatamente 1.000.000 de decodificacoes
  por `EvtxReader` e confirmacao de 1.000.000 em `EventCache.Count`: carga em
  580,737 s (1.721,95 eventos/s), pico de working set de 75,520 MiB, primeira
  pagina em 4,111 ms, contagem sem filtro em 134,859 ms e cache de 1,827 GiB.
- Riscos medidos nesta rodada: busca textual nao indexada em 3,963 s e 28,627 GiB
  de alocacoes gerenciadas acumuladas. `EventLoadService` nao foi executado;
  esta e uma limitacao de cobertura da medicao, nao uma falha observada.

### RNF-03 Confiabilidade
- `dotnet build` com 0 warnings.
- Tratamento explicito de: arquivo invalido, caminho inacessivel, evento corrompido, cancelamento.
- Nenhum erro oculto (sem catch vazio).

### RNF-04 Manutenibilidade
- Arquitetura em camadas (Core pura + App/UI separados).
- Dependencias externas limitadas a SQLite no app e xUnit nos testes.
- Codigo segui .editorconfig e dotnet format.

### RNF-05 Seguranca
- 0 findings HIGH/CRITICAL em semgrep/gitleaks/detect-secrets.
- Sem segredos em codigo.

## Fora de escopo (YAGNI)

- Logs remotos via RPC/WinRM.
- Edicao ou reescrita de .evtx.
- Persistencia de filtros entre sessoes.
- Dark mode / temas customizados.
- Multi-idioma da UI.
