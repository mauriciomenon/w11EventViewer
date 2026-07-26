# RECOVERY_BACKLOG - smin_event_viewer

Itens nao-bloqueantes, debito tecnico e melhorias futuras.
Cada item: contexto, impacto, esforco estimado (S/M/L).

Regra: registrar aqui tudo que nao for correcao de risco real durante um ciclo, para nao dispersar do fluxo principal.

---

## Pendencias atuais

| ID | Item | Impacto | Esforco | Status |
|---|---|---|---|---|
| RB-001 | Autenticar GitLab via CLI, HTTPS ou SSH | bloqueia force-push do historico limpo; nenhuma credencial esta disponivel neste ambiente | S | pendente |
| RB-002 | Configurar CI/CD no GitLab (.gitlab-ci.yml) com build + test + semgrep | automacao de checks | M | futuro |
| RB-004 | Smoke test E2E automatizado da UI (abrir .evtx de teste) | cobertura final | M | estagio final |
| RB-005 | Pre-commit hooks (gitleaks, dotnet format --verify) | prevenir commits sujos | S | futuro |
| RB-006 | Autocomplete de providers presentes no resultado | requisito de usabilidade ainda nao implementado | M | futuro |
| RB-007 | Restore NuGet em modo locked para todos os projetos | reproducibilidade completa das dependencias transitivas | S | futuro |
| RB-008 | Smoke runtime do executavel arm64 em Windows arm64 real | o artefato foi validado como PE ARM64, mas nao executado nesta maquina x64 | S | pendente |
| RB-009 | Quota fisica por bytes/eventos para o cache SQLite | uma unica carga muito grande ainda pode elevar o pico do arquivo | M | futuro |
| RB-011 | Publicar `main` e 14 tags com historico reescrito no GitLab | o remoto ainda contem os binarios ate o force-push autorizado | S | pendente |
| RB-013 | Medir a orquestracao de `EventLoadService` em carga nativa de 1M eventos | a rodada medida cobriu `EvtxReader` e `EventCache`, mas nao exercitou esse servico; nao ha falha observada | M | futuro |

## Como adicionar itens

Ao encontrar algo durante um ciclo que nao e correcao de risco real:

1. Nao parar o ciclo para resolver.
2. Adicionar linha neste arquivo com ID incremental (RB-00X).
3. Continuar o fluxo principal.
4. Revisar backlog em estagio final de consolidacao.

## Resolvidos

| ID | Evidencia | Status |
|---|---|---|
| RB-003 | Caminho nativo real: exatamente 1.000.000 de decodificacoes por `EvtxReader` e `EventCache.Count=1.000.000`; 580,737 s, 1.721,95 eventos/s, pico de 75,520 MiB, primeira pagina em 4,111 ms, contagem em 134,859 ms e cache de 1,827 GiB. Riscos medidos: busca textual em 3,963 s e 28,627 GiB de alocacoes acumuladas | resolvido |
| RB-010 | `EventLoadService`, `EventQueryService` e `CachedEventExporter` removem IO, SQLite e formatos do ViewModel; releitura respondeu a UI em no maximo 25 ms | resolvido |
| RB-012 | `.editorconfig` alinhado ao LF real do repositorio; `dotnet format --verify-no-changes` aprovado | resolvido |
