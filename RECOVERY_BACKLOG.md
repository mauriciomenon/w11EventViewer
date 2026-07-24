# RECOVERY_BACKLOG - smin_event_viewer

Itens nao-bloqueantes, debito tecnico e melhorias futuras.
Cada item: contexto, impacto, esforco estimado (S/M/L).

Regra: registrar aqui tudo que nao for correcao de risco real durante um ciclo, para nao dispersar do fluxo principal.

---

## Pendencias atuais

| ID | Item | Impacto | Esforco | Status |
|---|---|---|---|---|
| RB-001 | Autenticar glab (`glab auth login`) para criar repo GitLab via CLI | bloqueia criacao de repo via CLI; git push via SSH ja funciona | S | pendente |
| RB-002 | Configurar CI/CD no GitLab (.gitlab-ci.yml) com build + test + semgrep | automacao de checks | M | futuro |
| RB-003 | Adicionar BenchmarkDotNet para validar performance 1M+ eventos | confirmar RNF-02 | M | estagio final |
| RB-004 | Smoke test E2E automatizado da UI (abrir .evtx de teste) | cobertura final | M | estagio final |
| RB-005 | Pre-commit hooks (gitleaks, dotnet format --verify) | prevenir commits sujos | S | futuro |

## Como adicionar itens

Ao encontrar algo durante um ciclo que nao e correcao de risco real:

1. Nao parar o ciclo para resolver.
2. Adicionar linha neste arquivo com ID incremental (RB-00X).
3. Continuar o fluxo principal.
4. Revisar backlog em estagio final de consolidacao.

## Resolvidos

(nenhum ainda)
