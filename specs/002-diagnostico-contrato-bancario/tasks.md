# Tarefas — Diagnóstico de contrato bancário

## Sprint de 2026-11-27 a 2026-12-10

Objetivo local proposto: persistir e consultar o resultado da extração na US2. Capacidade a confirmar. A sincronização de US, tarefa, status e sprint está pendente por falta de acesso no MCP GitHub (401 no MCP do repositório e 422 por visibilidade no conector).

- [ ] T001 [US2] Implementar e validar o registro, processamento local e consulta de extração em `src/Justina.Api/Features/Documents/`, `src/Justina.Api/Features/ContractExtraction/`, `src/Justina.Worker/` e `deploy/local/Dockerfile`. FR-003, FR-004, FR-009 e FR-010. Teste independente em [quickstart.md](quickstart.md).

  Em revisão. Cadastro parceiro e consulta interna integrados. A migração, a extração em PDF misto, os builds e os testes locais estão registrados no quickstart. Validação da imagem Docker e aceitação da interface ainda pendentes.

## Product Backlog

- [ ] T002 [US1] Integrar contrato obrigatório e anexos ao cadastro em `src/Justina.Partner.Client/Features/Leads/` e `src/Justina.Api/Features/Leads/`. FR-001 e FR-002.
- [ ] T003 [US3] Implementar revisão e aprovação versionadas e emissão do PDF nas fatias `src/Justina.Api/Features/ContractExtraction/` e `src/Justina.Dashboard.Client/Features/Leads/`. Depende de T001. FR-005 e FR-006.
- [ ] T004 [US4] Integrar estado do diagnóstico aos quadros existentes e desativar agendamento depois de definir a transição dos legados em `src/Justina.Dashboard.Client/Features/Leads/`, `src/Justina.Partner.Client/Features/Leads/` e `src/Justina.Api/Features/Leads/`. Depende de T002 e T003. FR-007 e FR-008.
