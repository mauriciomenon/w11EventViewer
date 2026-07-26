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
| RB-010 | Separar coordenadores de carga, consulta e export do MainViewModel | reduzir tamanho e acoplamento sem alterar bindings/layout | L | futuro |
| RB-011 | Publicar `main` e 14 tags com historico reescrito no GitLab | o remoto ainda contem os binarios ate o force-push autorizado | S | pendente |
| RB-012 | Normalizar EOL e imports para `dotnet format --verify-no-changes` | habilitar gate de formatacao sem diff amplo nesta rodada | S | futuro |

## Como adicionar itens

Ao encontrar algo durante um ciclo que nao e correcao de risco real:

1. Nao parar o ciclo para resolver.
2. Adicionar linha neste arquivo com ID incremental (RB-00X).
3. Continuar o fluxo principal.
4. Revisar backlog em estagio final de consolidacao.

## Resolvidos

| ID | Evidencia | Status |
|---|---|---|
| RB-003 | Harness externo com 1M eventos: 42,19 s de insercao, 72,37 MiB de RAM, paginas de 300 em 12,46/1,97 ms e contagem em 120 ms | resolvido |
