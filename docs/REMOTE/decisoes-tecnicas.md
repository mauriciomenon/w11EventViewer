# Decisoes Tecnicas - w11EventViewer

Registro de decisoes arquiteturais (ADR-lite). Cada decisao traz contexto, opcoes consideradas e rationale.

---

## D-01 Plataforma: Windows-only

**Contexto:** o sistema deve ler .evtx do Windows 10/11/Server 2012+. Template de desenvolvimento menciona multiplataforma.

**Opcoes consideradas:**

- A. Windows-only com wevtapi.dll nativo + WPF.
- B. Multi-OS com parser puro de .evtx (sem wevtapi).
- C. Duas stacks (desktop Win + CLI multi-OS).

**Decisao:** A - Windows-only explicito.

**Rationale:**

- O formato .evtx e proprietario da Microsoft; a API `wevtapi.dll` (EvtQuery, EvtNext, EvtFormatMessage, EvtRender) e o mesmo motor do Visualizador de Eventos nativo.
- Um parser puro precisaria reimplementar toda a logica de message templates e resource files da Microsoft - alto risco de bugs e baixa fidelidade, contrariando o requisito de "sem erros".
- wevtapi.dll existe em todo Windows desde Server 2008 (cobre Server 2012 ate atual, Win10/11).
- A camada Core (filtros, modelos, export) fica pura e testavel em qualquer ambiente; apenas a UI e o reader P/Invoke sao Windows.
- WPF e nativo do Windows, performatico para DataGrid com milhares de linhas via virtualizacao.

**Consequencias:**

- O executavel nao roda em macOS/Linux. Aceitavel: .evtx nao e formato desses SOs de qualquer forma.
- Logica de negocio permanece multiplataforma em nivel de codigo.

---

## D-02 Stack: .NET 10 + C# + WPF

**Contexto:** escolha de runtime/framework.

**Decisao:** .NET 10 (net10.0-windows) + C# + WPF.

**Rationale:**

- .NET 10 e a release LTS atual (10.0.10 em jul/2026, SDK 10.0.302).
- WPF maduro para aplicacoes desktop Windows com DataGrid pesado.
- C# 14 disponivel no SDK 10.
- Single-file publish nativo.
- Acesso a Win32 (wevtapi) via P/Invoke direto, sem camadas.

---

## D-03 Leitura .evtx: wevtapi nativo via P/Invoke

**Contexto:** como ler o binario .evtx.

**Opcoes:**

- wevtapi.dll nativo (P/Invoke).
- Parser puro (System.Diagnostics.Eventing.Reader em .NET nao le .evtx externo).
- Pre-converter com wevtutil para XML.

**Decisao:** wevtapi.dll nativo via P/Invoke.

**Rationale:**

- `EvtQuery` + `EvtNext` faz leitura paginada (streaming), nao carregando tudo na memoria.
- `EvtFormatMessage` decodifica mensagens renderizadas (nao so XML cru).
- Tolerancia a logs dirty e eventos corrompidos individuais (pular sem abortar).
- Sem passo intermediario de conversao (vs wevtutil).

---

## D-04 UI: DataGrid virtualizado + abas detalhes

**Contexto:** performance com 1M+ eventos.

**Decisao:**

- `EnableRowVirtualization=True`, `EnableColumnVirtualization=True`, `VirtualizationMode=Recycling` no DataGrid.
- Somente a pagina visivel e materializada na colecao da UI.
- Mensagem e XML sao persistidos no cache para filtros e exportacao consistentes.

**Rationale:**

- Virtualizacao so instancia elementos visiveis (~30-50 linhas), nao todos.
- Recycling reutiliza containers, evitando GC pressure.
- Cache SQLite evita manter a carga completa como objetos .NET.

---

## D-05 Dependencias externas limitadas

**Contexto:** manter build "one-shot" sem restore quebrado.

**Decisao:** BCL/System.Text.Json, Microsoft.Data.Sqlite para cache local e xUnit para testes.

**Rationale:**

- CSV implementado manualmente com escape RFC4180 (nao usar CsvHelper).
- JSON via System.Text.Json.
- MVVM sem framework (RelayCommand proprio, ~20 linhas) em vez de CommunityToolkit.Mvvm.
- SQLite fornece transacoes, indices e paginacao sem manter 1M eventos em RAM.

---

## D-06 Documentacao: LOCAL vs REMOTE

**Contexto:** evitar poluicao do repo com rascunhos.

**Decisao:**

- `docs/LOCAL/` - rascunhos e anotacoes de trabalho. Excluido do git via .gitignore.
- `docs/REMOTE/` - documentacao tecnica limpa. Versionada.
- `README.md` na raiz (porta de entrada).

**Rationale:** separacao fisica e mais robusta que regras de "nao committar isto".

---

## D-07 Carga: decodificacao paralela e gravacao concorrente (0.9.0)

**Contexto:** a carga de 30 mil eventos levava 8 s. O perfil por etapa mostrou `EvtNext` em 0,2 s,
`EvtRender` e o parse do XML em cerca de 10% e `EvtFormatMessage` em cerca de 90% do tempo de decodificacao.

**Decisao:**

- Cada lote de 256 e decodificado com ate 8 trabalhadores; o resultado entra pelo indice e a ordem do arquivo se mantem.
- Handles de metadata por provider sao divididos entre os trabalhadores; um handle serve um trabalhador por vez.
- O leitor enche um canal limitado e a gravacao no SQLite corre ao mesmo tempo.
- Nao feito, com medida: trocar `XDocument` por `XmlReader` (o parse e menos de 10% do tempo, dividido entre os
  trabalhadores); buffer reaproveitado sozinho nao mudou o tempo.
- Nao feito, por risco: esquema novo do cache com id inteiro de carga (a gravacao deixou de ser o gargalo) e
  cache de modelo de mensagem por provider e EventID para evitar `EvtFormatMessage` (maior ganho possivel, mas o
  texto pode divergir do que o Windows formata).

**Rationale:** paralelizar o que domina o tempo e manter o resultado identico. O modo `checksum` do
`EvtxSmokeTest` compara todos os campos de todos os eventos; mudanca no leitor so entra com o mesmo resultado.

---

## D-08 Camadas num assembly so, conferidas por teste (0.9.0)

**Contexto:** Core, Storage, Services, ViewModels e Views sao pastas do mesmo projeto; o compilador nao barra
uma importacao para cima. Havia duas quebras: Storage importava Services e Services abria dialogos WPF.

**Decisao:** manter um assembly e conferir a ordem das camadas em `LayerRulesTests`. Dialogos ficam em Views
atras de `IEventDialogs`.

**Rationale:** separar em varios projetos custaria mais que o problema; o teste falha na mesma hora em que a
quebra entra.

**Limite:** o teste compara texto, linha por linha, e pega a escrita comum: `using`, nome completo, nome curto
da pasta, alias, identificador com `@` e espaco antes do `;`. Escrita feita para escapar passa: alias do
namespace raiz (`using EV = EvtxViewer;` e depois `EV.Services.Tipo`), espaco em volta do ponto e diretiva
partida em duas linhas.
Nenhuma dessas formas existe no codigo; barrar todas pede analise de simbolos, nao de texto.

---

## D-09 Evento sem mensagem e registro ignorado (0.9.0)

**Contexto:** a grade mostra "(sem mensagem)" em 1.277 de 30.088 eventos de um `Application.evtx` e em 173 de
36.949 de um `System.evtx`. Medido por causa: o provider nao tem metadata registrada na maquina (1.277 e 17) ou
`EvtFormatMessage` devolve o erro 15033, recurso do idioma ausente (156, de um provider so; a tentativa em
en-US falha com o erro 15100). Registro com XML ilegivel saia da carga sem aviso na tela.

**Decisao:**

- `EvtFormatMessage` com erro 15029, 15030 ou 15031 (marcador sem valor no modelo) entrega o texto, e o leitor o
  usa, como faz `NativeWrapper.cs` do `System.Diagnostics.EventLog` do .NET. Em 631 mil eventos de 253 canais da
  maquina de desenvolvimento esse caso nao trouxe texto nenhuma vez (2 eventos com o erro 15031, sem texto); a
  maior causa de evento sem mensagem ali e o erro 15028, mensagem que o provider nao define (104.700 eventos).
- O leitor conta os registros ignorados e avisa no painel de log ao fim da leitura.
- Nao feito: montar um texto substituto com os dados do evento quando o provider nao tem metadata, como faz o
  Visualizador de Eventos do Windows. Muda o texto de cerca de 4% dos eventos do `Application` e o resultado da
  busca; e decisao de produto.

**Rationale:** o que a API entrega aparece; o que falta fica visivel e contado, sem texto inventado.

---

## D-10 Limpar cache em passos (0.9.0)

**Contexto:** o cache tem um lock unico de escrita, e a tela o usa ao abrir um log (`SetMeta` e
`TryGetCompletedLoad` em `StartLoad`). Medido com 8 cargas e 451 MiB, com o notebook na bateria: a limpeza
segurava o lock 20 s, e quem abrisse um log nesse intervalo ficava com a janela parada o mesmo tempo.

**Decisao:** `ClearCompletedLoads` tira as cargas de `loads` de uma vez e depois apaga os eventos orfaos e devolve
as paginas livres em passos (2.000 eventos, 2.048 paginas), soltando o lock entre eles. Na mesma medicao a pior
espera caiu para 0,37 s e a limpeza inteira passou de 20 s para 29 s. A abertura do cache ja apaga eventos
orfaos, entao uma limpeza interrompida termina na proxima abertura. O laco das paginas para no passo que nao
devolve nenhuma: sem isso, um arquivo que nao ficou em `auto_vacuum` incremental prendia a limpeza para sempre.
O numero de passos tambem tem teto, calculado das paginas livres contadas antes do primeiro
(`CountReleaseSteps`): o laco termina mesmo se outro processo mexer na lista de paginas livres entre os passos.

**Nao feito:** tirar da thread da tela as duas chamadas ao cache em `StartLoad`. Resolve a espera na origem, mas
muda o fim sincrono da falha de preparo e do cache-hit, que os testes de `MainViewModelTests` fixam.

**Rationale:** a limpeza roda em segundo plano e pode demorar mais; a janela nao pode parar.
