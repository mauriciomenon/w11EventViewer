# Intelligent Event Analysis Design

## Goal

Adicionar uma aba `Analise` vinculada aos filtros existentes e uma navegacao
dinamica de protecao na arvore esquerda. A aplicacao deve descobrir produtos
instalados pelo Windows Security Center e evidencia historica por canais
registrados ou eventos carregados, sem obrigar o usuario a adivinhar o
antivirus e sem exibir fabricantes ausentes.

## Constraints

- Preservar a estrutura principal: arvore esquerda, grid central e detalhes a
  direita.
- Preservar Segoe UI, tamanhos, cores, botoes, margens, bordas e recursos WPF
  existentes.
- Somente `Logs do Windows` inicia expandido. Todos os outros grupos iniciam
  recolhidos.
- `Filtros` e `Analise` usam uma unica fonte de estado.
- Nenhum Event ID identifica produto sozinho em canal compartilhado.
- Nao adicionar motor de plugins, linguagem de regras ou dependencia de
  graficos.
- Nao carregar a colecao completa de eventos em memoria.
- Nao adicionar testes ao repositorio. Usar testes existentes, harnesses
  externos descartaveis, build Release e smoke visual.
- Nao criar branch, worktree ou PR.

## Selected Approach

Usar um catalogo declarativo compilado no aplicativo e descoberta automatica
sobre canais registrados e agregados do cache.

Alternativas rejeitadas:

- Arvore fixa com todos os fabricantes: mostra opcoes inexistentes e exige
  tentativa e erro.
- Motor externo de regras: aumenta configuracao, validacao e superficie de
  erro sem necessidade atual.
- Regras espalhadas no view model: duplica filtros e torna manutencao e
  extensao perigosas.

## User Experience

### Existing navigation

A arvore esquerda mantem a posicao e o comportamento atual.

- `Logs do Windows` inicia expandido.
- Grupos existentes iniciam recolhidos.
- Um grupo recolhido `Protecao detectada` e preenchido apenas com produtos
  encontrados.
- Produtos com canal dedicado usam esse canal.
- Produtos que escrevem em `Application`, `System` ou `Security` usam canal,
  provider e regra de evento juntos.
- Um produto desaparece da arvore quando nao consta no inventario suportado,
  nao possui canal registrado e nao tem evento correspondente na carga atual.
- Cada node possui `SystemKey` estavel e uma acao explicita: grupo, carregar
  canal, aplicar selecao de analise ou informativo. O grupo dinamico e
  localizado por `SystemKey`, nunca por posicao ou pelo primeiro node dinamico.
- Atualizar a descoberta preserva expansao e selecao dos nodes que continuam
  presentes.

### Filters and analysis tabs

O bloco atual de filtros vira um `TabControl` compacto:

- Aba `Filtros`: contem o layout atual sem reposicionar seus controles.
- Aba `Analise`: mostra contexto, escopo, produtos, categorias, resumo e
  graficos compactos.
- A grid continua abaixo do bloco e os detalhes continuam a direita.

A aba `Analise` exibe:

- Seletor visivel `Carga completa` / `Filtro atual`.
- Texto `Analise vinculada aos filtros`.
- Descricao do filtro compartilhado em uso.
- Familias e categorias somente quando a contagem for maior que zero.
- Produtos instalados podem aparecer sem categoria, claramente marcados como
  `Sem eventos nesta carga`.
- Contagem total, correspondencias, provider principal e horario de pico.
- Top Event IDs, distribuicao por provider, frequencia por hora e timeline.
- Acao `Recomecar filtros`, que limpa refinamento de analise e campos manuais.
- Acao `Exportar resumo`, que grava agregados e contexto sem exportar imagens.

Clicar em familia, produto ou categoria atualiza a grid e a aba `Filtros`.
Alterar filtros manuais atualiza a analise quando o escopo for `Filtro atual`.

Quando uma selecao de analise nao puder ser expressa pelos campos simples
existentes, a aba `Filtros` mostra um chip removivel, por exemplo
`Analise: Antivirus > Atualizacao`. Assim nenhum filtro fica oculto.

## Architecture

### AnalysisProfileCatalog

Arquivo estatico e imutavel com definicoes declarativas:

```text
AnalysisFamilyProfile
  Id
  DisplayName
  Products[]
  Categories[]

AnalysisProductProfile
  Id
  DisplayName
  ProviderAliases[]
  ChannelPatterns[]
  Rules[]

AnalysisEventRule
  CategoryId
  Channels[]
  Providers[]
  EventIds[]
  MessageTerms[]
  Confidence
```

O catalogo nao acessa UI, SQLite ou Windows. Ele somente descreve assinaturas.

Niveis de confianca:

- `Exact`: canal/provider e Event IDs documentados.
- `RecognizedProduct`: canal/provider reconhecido, mas sem catalogo oficial
  completo de IDs. A categoria permanece `Eventos gerais` ou usa regra textual
  explicitamente marcada.
- `UncataloguedSecurity`: provider ou canal contem indicacao clara de produto
  de seguranca, mas nao permite atribuir fabricante ou categoria.

### EventAnalysisService

Servico de consulta sobre `EventCache`.

Entradas:

- Carga atual.
- Filtro manual compartilhado.
- Escopo `FullLoad` ou `CurrentFilter`.

Saida:

- Produtos e categorias encontrados.
- Totais por familia, produto, categoria, provider, Event ID, severidade e
  hora.
- Top providers e Event IDs.
- Serie horaria para timeline.
- Clausulas estruturadas usadas para refinar a grid.

As consultas executam `GROUP BY` no SQLite usando a geracao publicada. Nao
materializam todos os `EventRecord`. Cancelamento e geracao seguem o mesmo
padrao de `EventQueryService`.

`FullLoad` ignora filtro manual e selecao de analise. `CurrentFilter` aplica
somente o filtro manual e `MinOccurrences`. A selecao de familia, produto ou
categoria refina a grid, mas nao restringe os agregados do painel; assim as
alternativas nao desaparecem depois de um clique.

A primeira analise inicia somente para um `CompleteLoad` publicado. Uma carga
parcial pode alimentar a grid durante streaming, mas nunca substitui os
agregados confirmados da aba.

### Shared filter

`EventFilterViewModel` continua dono dos campos manuais e recebe uma selecao
opcional `AnalysisPresetSelection`. Ele produz um snapshot imutavel:

```text
EventQuerySpec
  ManualFilter
  MinOccurrences
  AnalysisClauses[]
  AnalysisLabel
```

O filtro final e:

```text
manual fields AND (analysis clause 1 OR analysis clause 2 OR ...)
```

Cada clausula de analise combina canal, provider, Event IDs e, apenas quando
necessario, texto. Isso impede colisoes de IDs entre fabricantes.

Paginacao, contagem, exportacao de eventos e descricao do filtro recebem o
mesmo `EventQuerySpec`. A traducao SQL e feita uma unica vez pelo caminho
compartilhado; nenhum consumidor recompone ou simplifica as clausulas.

O `MainViewModel` apenas coordena:

- Carga publicada.
- Atualizacao de filtros.
- Atualizacao cancelavel da analise.
- Sincronizacao da arvore dinamica.

A logica de catalogo, descoberta e agregacao nao entra no `MainViewModel`.

### SecurityProductInventoryService

Consulta viva e separada para Windows cliente:

- Usa `IWSCProductList` com `WSC_SECURITY_PROVIDER_ANTIVIRUS` e
  `WSC_SECURITY_PROVIDER_FIREWALL`.
- Le nome, estado, assinatura, timestamp, caminho de remediacao, GUID e produto
  padrao por `IWscProduct`.
- Nao usa `SecurityCenter2`, bitmask comunitario ou PowerShell.
- Nao adiciona pacote NuGet; o contrato COM fica isolado em interop pequeno.
- Falha ou indisponibilidade do Windows Security Center produz inventario
  vazio com aviso objetivo, sem impedir leitura e analise de EVTX.

`IWSCProductList` nao possui suporte oficial em Windows Server. Nesse ambiente,
o painel usa somente canais registrados e evidencia historica dos eventos, com
rotulo explicito. Um EVTX offline nunca e apresentado como inventario atual.

Fontes:

- [IWSCProductList](https://learn.microsoft.com/en-us/windows/win32/api/iwscapi/nn-iwscapi-iwscproductlist).
- [IWscProduct](https://learn.microsoft.com/en-us/windows/win32/api/iwscapi/nn-iwscapi-iwscproduct).
- [Security product states](https://learn.microsoft.com/en-us/windows/win32/api/iwscapi/ne-iwscapi-wsc_security_product_state).
- [Signature status](https://learn.microsoft.com/en-us/windows/win32/api/iwscapi/ne-iwscapi-wsc_security_signature_status).

### EventAnalysisViewModel

Componente de apresentacao separado:

- Estado do escopo.
- Familias, produtos, categorias e agregados visiveis.
- Comandos de refinamento, limpeza e exportacao.
- Geracao/cancelamento da consulta de analise.
- Modelos de barras normalizadas para graficos WPF simples.

Nao abre arquivos, nao consulta SQLite diretamente e nao manipula a arvore de
logs.

`EventAnalysisViewModel` e o unico dono da geracao e do CTS de analise.
`EventAnalysisService` e stateless e apenas respeita o token recebido. O
`MainViewModel` registra a tarefa retornada no lifecycle ja existente, chama
`Supersede` ao iniciar nova carga e aguarda a tarefa antes de fechar o cache.

## Discovery

A descoberta combina tres fontes:

1. Inventario vivo de antivirus e firewall pelo Windows Security Center,
   somente quando suportado.
2. Canais retornados pelo `EvtxReader.EnumerateChannels`.
3. Pares distintos de `log_name`, `provider` e `event_id` encontrados na carga
   publicada.

Fluxo:

1. Normalizar nomes dos produtos instalados contra aliases do catalogo.
2. Comparar canais registrados com `ChannelPatterns`.
3. Agregar providers, canais e IDs presentes no cache.
4. Casar primeiro canal/provider, depois Event ID.
5. Usar termos de mensagem apenas quando a fonte oficial nao publica IDs e
   rotular o resultado como classificacao textual.
6. Exibir produto instalado mesmo sem eventos, mas sem oferecer categorias ou
   filtros vazios.
7. Exibir categorias somente quando possuem evidencia.
8. Exibir provider de seguranca nao reconhecido como `Nao catalogado`.
9. Todo item retornado pelo inventario vivo cria node ou card informativo,
   mesmo sem alias conhecido. `ProfileId` e opcional e produto desconhecido
   nunca recebe categoria ou filtro fabricado.

Nao consultar todo o log `Application` no startup. Isso evita custo alto e
travamento. Produtos sem canal dedicado aparecem quando uma carga relevante
for analisada.

## Initial Families

O painel reutiliza as familias ja existentes:

- Antivirus e protecao.
- Windows Firewall.
- Hardware e disco.
- Seguranca e autenticacao.
- Servicos e drivers.
- Aplicativos e travamentos.
- Rede.
- Energia.
- Windows Update.
- Software e instalacao.
- Politicas de grupo.
- Desempenho e recursos.
- Ativacao e licenca.

As familias fora de protecao usam os presets existentes como ponto inicial,
mas passam pelo mesmo modelo declarativo e pelas mesmas agregacoes.

## Antivirus Coverage

### Microsoft Defender Antivirus

- Canal moderno: `Microsoft-Windows-Windows Defender/Operational`.
- Provider: `Microsoft-Windows-Windows Defender`.
- Categorias documentadas:
  - Scan: `1000-1002`, `2030-2031`.
  - Deteccao, quarentena e remediacao: `1006-1015`, `1116-1119`.
  - Definicoes/security intelligence: `2000`, `2001`, `2004`, `2010-2013`.
  - Engine/platform update e load: `2002-2007`.
  - Cloud e amostras: `2020`, `2021`, `2050`.
  - Suporte/EOL: `2040-2042`.
  - Saude e estado: `1150`, `1151`, `3002`, `3007`, `5000`, `5001`,
    `5004`, `5007-5013`.
  - Expiracao da plataforma: `5100`, `5101`.
- Fonte: [Microsoft Defender Antivirus event IDs](https://learn.microsoft.com/en-us/defender-endpoint/troubleshoot-microsoft-defender-antivirus).

`5100/5101` sao expiracao da plataforma antimalware, nao prova de expiracao de
assinatura comercial.

### Microsoft Antimalware legacy

- Canal: `System`.
- Provider: `Microsoft Antimalware`.
- IDs oficiais seguros para deteccao/remediacao: `1116-1119`.
- Inclui Microsoft Security Essentials, Forefront Endpoint Protection, System
  Center Endpoint Protection e Azure Antimalware legado.
- Fonte: [Windows Event Forwarding baseline](https://learn.microsoft.com/en-us/windows/security/operating-system-security/device-management/use-windows-event-forwarding-to-assist-in-intrusion-detection).

IDs modernos do Defender nao sao copiados para o provider legado.

### Symantec and Norton

- Symantec Endpoint Protection reconhece providers
  `Symantec Antivirus` e `Symantec AntiVirus`.
- IDs oficiais parciais:
  - `40`: definicoes ausentes/invalidas.
  - `73`: falha SONAR.
  - `74`: falha de definicao SONAR.
  - `80`: falha ao carregar definicoes recentes.
- Fontes Broadcom:
  [ID 40](https://knowledge.broadcom.com/external/article/151269/event-id-40-symantec-endpoint-protection.html),
  [ID 73](https://knowledge.broadcom.com/external/article?articleId=165152),
  [ID 74](https://knowledge.broadcom.com/external/article/231204/tamper-protection-does-not-work-as-expec.html),
  [ID 80](https://knowledge.broadcom.com/external/article/151121/new-fixes-and-component-versions-in-syma.html).
- Norton consumer nao possui catalogo oficial acessivel de Windows Event Log.
  Ele somente aparece se provider/canal observado contiver uma assinatura
  reconhecivel; eventos permanecem `Eventos gerais` ou classificacao textual.

Symantec Mail Security e Symantec Protection Engine sao produtos separados.
Seus IDs nao sao reutilizados no Endpoint Protection ou Norton.

### McAfee/Trellix, AVG/Avast and other products

McAfee/Trellix, AVG/Avast, Kaspersky, ESET, Bitdefender, Sophos, Trend Micro,
F-Secure, Panda, Malwarebytes, Webroot, CrowdStrike e SentinelOne entram como
aliases de produto/provider/canal.

Sem fonte oficial de Event IDs:

- O produto pode ser reconhecido pelo provider/canal observado.
- Eventos aparecem como gerais.
- Classificacao por mensagem e marcada como textual.
- Nenhum ID e inventado ou transferido de outro produto.

O catalogo pode crescer por adicao de dados, sem alterar consulta, UI ou
coordenacao.

## Windows Firewall Coverage

Familia `Windows Firewall` reconhece o provider
`Microsoft-Windows-Security-Auditing` no canal `Security`.

Categorias iniciais:

- Aplicativo bloqueado ao receber conexao: `5031`.
- Pacote bloqueado: `5152`, `5153`.
- Listen permitido/bloqueado: `5154`, `5155`.
- Conexao permitida/bloqueada: `5156`, `5157`.
- Bind permitido/bloqueado: `5158`, `5159`.
- Inicio e parada do servico: `5024`, `5025`, `5030`.
- Falhas de politica, driver ou notificacao: `5027-5029`, `5032-5035`, `5037`.
- Regra/politica/perfil: `4944-4954`, `4956-4958`.
- Integracao historica de produto de filtragem: `6406`, `6408`.

Eventos de alto volume, principalmente permissoes, nao iniciam um filtro
automatico. O painel mostra contagem e exige clique do usuario.

`515x` representa Windows Filtering Platform e pode envolver filtros de
terceiros. O painel nao atribui automaticamente cada bloqueio ao Windows
Defender Firewall. Em Windows 11 e Windows Server 2022 ou posteriores, usa
`Filter Origin` quando presente; em versoes anteriores mantem a atribuicao como
WFP.

Canal complementar reconhecido:

- Provider: `Microsoft-Windows-Windows Firewall With Advanced Security`.
- Canal principal:
  `Microsoft-Windows-Windows Firewall With Advanced Security/Firewall`.
- Canais verbose e ConnectionSecurity sao mostrados somente quando registrados.
- IDs `2002-2006`, `2008-2011`, `2032`, `2033`, `2043` sao classificados como
  operacionais dependentes da versao do manifesto, separados dos eventos de
  auditoria portaveis.

Fontes:

- [Windows Firewall filter origin audit](https://learn.microsoft.com/en-us/windows/security/operating-system-security/network-security/windows-firewall/filter-origin-documentation).
- [Advanced audit policy event list](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/plan/security-best-practices/advanced-audit-policy-configuration).
- [Audit MPSSVC rule-level policy change](https://learn.microsoft.com/en-us/previous-versions/windows/it-pro/windows-10/security/threat-protection/auditing/audit-mpssvc-rule-level-policy-change).
- [Audit other system events](https://learn.microsoft.com/en-us/previous-versions/windows/it-pro/windows-10/security/threat-protection/auditing/audit-other-system-events).

Novos IDs de politica, regra, servico ou configuracao entram somente quando
confirmados por fonte Microsoft oficial.

## Reports and charts

Graficos nao usam biblioteca externa.

- Barras horizontais: top Event IDs e providers.
- Histograma: contagem por hora.
- Timeline: 24 pontos horarios ou buckets calculados conforme periodo.
- Pizza nao sera implementada; barras sao mais legiveis e mais simples em WPF.

`Exportar resumo` captura um `AnalysisExportSnapshot` imutavel contendo carga,
escopo, filtro manual, selecao de analise, horario e exatamente os agregados
exibidos. A operacao entra no `EventExportCoordinator`, que centraliza
lifecycle, cancelamento e estado de exportacao.

O arquivo `.zip` atomico contem:

- `Resumo.csv`.
- `EventosPorId.csv`.
- `EventosPorProvider.csv`.
- `EventosPorHora.csv`.
- `EventosPorCategoria.csv`.

O ZIP e escrito em arquivo temporario no mesmo diretorio. Depois de fechado,
usa `File.Replace` quando o destino ja existe e `File.Move` quando nao existe.
Falha ou cancelamento preserva o destino anterior e remove apenas o temporario.

## Error Handling

- Consulta cancelada por filtro/carga mais nova nao altera UI.
- Falha de uma consulta mantem grid e filtros; a aba mostra erro objetivo e o
  log recebe a excecao completa.
- Regra invalida no catalogo falha no startup com mensagem clara; nao e
  ignorada.
- Falha ao enumerar canais nao impede analise de arquivo EVTX.
- Provider desconhecido nunca recebe fabricante inventado.
- Exportacao cancelada remove temporario e preserva destino anterior.

## Performance

- A primeira analise inicia apenas depois de uma carga completa publicada.
- Alteracoes rapidas cancelam a consulta anterior.
- O escopo `Filtro atual` reutiliza `EventCacheQuery`.
- Resultados de analise sao pequenos e limitados a agregados.
- Nenhuma consulta de analise roda no dispatcher WPF.
- A carga completa executa uma varredura limitada com `GROUP BY`; os indices
  atuais nao cobrem toda a combinacao `log_name/provider/event_id/hour`.
- Registrar `EXPLAIN QUERY PLAN` e benchmark antes de adicionar indice ou
  tabela materializada. Nenhuma mudanca de schema entra sem evidencia.
- Metas para 1.000.000 de eventos sinteticos: nenhum bloqueio do dispatcher
  acima de 100 ms, cancelamento observado em ate 500 ms, analise fria em ate
  10 s e repeticao quente em ate 5 s no ambiente de validacao.

## Validation

- `dotnet format --verify-no-changes`.
- Build Release com warnings como erros.
- Os 50 testes existentes, sem criar testes no repositorio.
- Harness externo para:
  - Defender moderno.
  - Microsoft Antimalware legado.
  - Symantec parcial.
  - Provider desconhecido.
  - Windows Firewall.
  - Colisao do mesmo Event ID entre providers.
  - Escopo completo versus filtro atual.
  - Cancelamento e substituicao de analise.
- Benchmark externo de agregacao sobre 1.000.000 de eventos no cache.
- Smoke visual:
  - Layout principal preservado.
  - Somente `Logs do Windows` expandido.
  - Filtros compartilhados entre abas.
  - Somente produtos/categorias detectados visiveis.
  - UI responsiva durante consulta.
  - Aba limitada a 280 px com scroll interno e listas virtualizadas.
  - Viewports 1366x768 e 1920x1080 em 100% e 150% de escala.

## Documentation

O README deve usar comandos corretos para PowerShell:

```powershell
.\build.bat win-x64
.\build.bat win-arm64
```

Deve informar a pasta final `dist\` e diferenciar executar pelo codigo-fonte de
publicar executavel standalone.

## Out of Scope

- Diagnosticar causa de estado ruim alem dos campos publicados pelo Windows
  Security Center.
- Consultar consoles cloud dos fabricantes.
- Alterar configuracao de antivirus ou Firewall.
- Habilitar politicas de auditoria automaticamente.
- Baixar catalogos pela internet.
- Executar remediacao.
- Inferir causa raiz sem evidencia.
- Criar sistema generico de plugins ou scripts.

## Acceptance Criteria

- Nenhum fabricante ausente aparece como opcao fixa.
- Produtos com evidencia aparecem automaticamente.
- Produtos instalados aparecem automaticamente em Windows cliente quando o
  Windows Security Center disponibiliza o inventario.
- Windows Server e EVTX offline distinguem evidencia historica de inventario
  atual.
- Defender moderno usa o canal `Operational`, nao `Application`.
- Windows Firewall aparece como familia detectada quando os eventos suportados
  existem.
- Arvore e painel usam as mesmas definicoes de perfil.
- Refinamento na analise atualiza filtros e grid.
- Alteracao na aba Filtros atualiza a analise no modo `Filtro atual`.
- `Recomecar filtros` limpa todo estado compartilhado.
- Somente `Logs do Windows` inicia expandido.
- Fontes, cores, botoes, espacamentos e posicoes principais permanecem
  coerentes com a interface atual.
- Analise de 1.000.000 de eventos nao bloqueia a UI nem materializa todos os
  registros.
- Build, testes existentes, harnesses externos e smoke visual passam.
