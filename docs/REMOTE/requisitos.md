# Requisitos - w11EventViewer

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
- Botao "Documentacao Microsoft" abre Windows Update Logs para
  `Microsoft-Windows-WindowsUpdateClient`, Windows Installer event logging para `MsiInstaller`
  e busca Microsoft Learn para os demais providers.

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
- Drag and drop aceita um unico `.evtx`, confirma antes de ler e permite abrir nesta ou em nova janela.
- A janela mantem uma unica fonte ativa. Arquivos, canais locais, hosts e caches sao identificados
  separadamente; a barra e o titulo mostram Fonte e Host da carga ativa.

### RF-08 Analise e protecao detectada
- A tela deve oferecer uma aba Analise ao lado de Filtros, sem mover a arvore, a grid ou os detalhes.
- A analise deve mostrar total, escopo, pico por hora, Top EventIds, providers, familias e categorias.
- A escolha de familia, produto ou categoria deve aplicar o mesmo filtro estruturado usado pela tela principal.
- O usuario deve poder escolher carga completa ou filtro atual e recomecar filtros pelo mesmo comando da aba Filtros.
- "Protecao encontrada no log" deve vir somente de providers, canais e eventos do `CacheLoad` ativo,
  incluindo Firewall Windows e catalogo multi-vendor de antivirus.
- "Inventario da maquina local" usa Windows Security Center somente quando a fonte ativa e um canal local;
  nunca aparece como evidencia de um EVTX.
- Um produto detectado so pode abrir filtro se houver evidencia em um canal registrado.
- Windows Update separa instalacao concluida (Event ID 19), inicio (43), falha (20) e reinicio necessario
  (21); MSI separa instalacao, falha, remocao e reparacao ou reinstalacao (1035).

### RF-09 Exportacao do resumo
- A aba Analise deve exportar ZIP UTF-8 sem BOM com `Resumo.csv`, `EventosPorId.csv`, `EventosPorProvider.csv`, `EventosPorHora.csv` e `EventosPorCategoria.csv`.
- O ZIP deve ser escrito em temporario no mesmo diretorio e substituir o destino somente apos terminar, preservando o arquivo anterior em falha ou cancelamento.

## Nao-funcionais

### RNF-01 Plataforma
- Runtime Windows-only (wevtapi.dll + WPF).
- Justificativa: formato .evtx e API wevtapi sao intrinsecamente Windows.

### RNF-02 Desempenho
- Suportar arquivos com 1M+ eventos sem travar a UI.
- Virtualizacao de DataGrid (so instanciar linhas visiveis).
- Leitura streaming em lotes, cache em disco e paginacao da colecao visual.
- Validacao externa full-path com exatamente 1.000.000 de registros no
  produtor, em `EventLoadResult.Count` e em `EventCache.Count`, passando por
  `EvtxReader`, `EventLoadService` e `EventCache`: carga em 738.9427759 s
  (1,353.284764 eventos/s), pico de working set de 65.012 MiB, pico de heap
  gerenciado de 11.021 MiB, primeira pagina em 4.5769 ms, contagem sem filtro
  em 186.1165 ms e cache de 1.918 GiB.
- Riscos medidos: busca textual nao indexada em 4.0259028 s e 28.642 GiB de
  alocacoes gerenciadas acumuladas. A rodada foi single-shot, usou callbacks
  no-op, `previousLoad` ja concluido e `CancellationToken.None`; nao mede
  variancia, dispatch de UI nem cancelamento.

- Medicao da versao 0.9.0 (`EvtxSmokeTest bench`, Release, 8 processadores logicos, um arquivo por vez):
  `Application.evtx` com 30.088 eventos carrega em 2,3 a 2,5 s (antes 8,19 s) e `System.evtx` com 36.949
  eventos em 2,8 a 3,2 s (antes 10,11 s). A leitura sozinha caiu de 6,87 s para 2,20 s e de 8,29 s para 2,32 s.
  A busca textual "error" caiu de 0,28 s para 0,18 s e de 0,36 s para 0,27 s. O cache continua com 71,7 MiB e
  84,2 MiB. `EvtFormatMessage` responde por cerca de 90% do tempo de decodificacao; `EvtNext` sozinho le os
  mesmos arquivos em 0,2 s. A carga de 1.000.000 de registros acima nao foi refeita nesta versao.

### RNF-03 Confiabilidade
- `dotnet build` com 0 warnings.
- Tratamento explicito de: arquivo invalido, caminho inacessivel, evento corrompido, cancelamento.
- Nenhum erro oculto (sem catch vazio).
- Excecoes nao tratadas do Dispatcher e tarefas nao observadas sao registradas em log persistente e no
  painel de erros quando a janela estiver disponivel.

### RNF-04 Manutenibilidade
- Arquitetura em camadas (Core pura + App/UI separados); `LayerRulesTests` falha quando uma camada importa a de cima.
- `jscpd --min-tokens 70` em `src` e `tests` sem clones.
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
- Varios arquivos EVTX e correlacao de hosts na mesma janela.
