# Decisoes Tecnicas - smin_event_viewer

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

- `docs/LOCAL/` - rascunhos, transcripts de IA, brainstorm. Excluido do git via .gitignore.
- `docs/REMOTE/` - documentacao tecnica limpa. Versionada.
- `README.md` na raiz (porta de entrada).

**Rationale:** separacao fisica e mais robusta que regras de "nao committar isto".
