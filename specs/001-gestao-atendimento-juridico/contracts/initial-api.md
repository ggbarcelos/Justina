# Contratos HTTP de negócio — entrega inicial

Base `/api/v1`, JSON `camelCase`, IDs opacos e timestamps ISO 8601 UTC. Arquivo entra por `multipart/form-data` e sai por stream PDF com `Cache-Control: no-store`; demais respostas autenticadas também são `no-store`. Cada rota/verbo exige teste no pipeline real. DTOs jamais expõem entidades EF. `Idempotency-Key` é exigido em confirmações/reagendamentos e geração de efeitos externos; `If-Match` ou `expectedVersion` protege edições concorrentes. [Acesso](access.md) define falhas comuns.

| Método e rota | Contrato essencial | Resposta/erros específicos | Rastreio |
| --- | --- | --- | --- |
| `POST /leads` | `{ name, contact, email, reason, partnerId? }` | 201 `{ attendanceId, status }`; 400 por campo; não expor atendimentos de terceiros | FR-009–011 |
| `GET /attendances` | filtros de fila, página/cursor | 200 lista de `{ id, stage, status, pendingCount, assignedTo? }` conforme permissão | FR-010, FR-027 |
| `GET /attendances/{id}` | ID | 200 detalhe permitido, pendências e histórico autorizado; 404 para outro parceiro | FR-003–004, FR-027 |
| `POST /attendances/{id}/assignment` | `{ commercialUserId, expectedVersion }` | 200 responsável e versão; 409 concorrência/inelegível | FR-011 |
| `PUT /settings/assignment` | `{ mode: manual|rotation, expectedVersion }` | 200 política; administrador; 409 concorrência | FR-011 |
| `POST /client-access` | `{ attendanceId, stage }` | 202 resposta neutra; envia acesso ao e-mail validado | FR-009, FR-013 |
| `POST /client-access/redeem` | token temporário | 200 sessão limitada a atendimento/etapa; 401 expirado/usado/inválido | FR-009, FR-013 |
| `GET /attendances/{id}/schedule-options` | janela solicitada | 200 horários livres ou pendência de disponibilidade; 503 externo indisponível | FR-012–013 |
| `POST /attendances/{id}/meeting` | horário, participantes, chave idempotente | 201 só após criar evento Outlook online Teams, guardar ID e `onlineMeeting.joinUrl`; 409 conflito com novas opções; 503 sem confirmação | FR-013–014 |
| `PUT /attendances/{id}/meeting` | novo horário, revisão, chave idempotente | 200 só após atualizar evento e histórico; 409 conflito; 503 mantém estado anterior e reconcilia o Graph | FR-015–016 |
| `POST /attendances/{id}/meeting/occurrence` | `{ occurred, expectedVersion }` | 200 estado/pendência; não inferir ocorrência pela data | FR-017 |
| `POST /attendances/{id}/meeting/content-authorization` | reunião, fonte, finalidade e referência auditável; ator/papel obtidos da sessão | 201 autorização versionada; 403 se papel não habilitado; 409 enquanto política de papéis e artefatos derivados não estiver aprovada | FR-018 |
| `POST /attendances/{id}/meeting/content-authorization/revoke` | versão da autorização e motivo | 200 revogação auditada que impede novos processamentos; 403 se papel não habilitado; 409 em conflito de versão | FR-018 |
| `POST /attendances/{id}/meeting/content` | referência, tipo, origem e ID do conteúdo obtido de forma autorizada | 202 associação/pendência; link Teams sem transcrição não é conteúdo; sem artefato válido não gera ata | FR-018 |
| `POST /attendances/{id}/minutes/generate` | reunião/versão | 202 intenção pendente; 403 sem permissão da ação de IA; 409 sem autorização vigente no escopo, política aprovada ou conteúdo; worker revalida autorização/permissão antes de enviar conteúdo; falha IA deixa pendência | FR-005, FR-018–021 |
| `PUT /attendances/{id}/minutes` | campos, origem, estado, revisão; via manual ou correção | 200 nova versão; 400 campos, 409 revisão | FR-019–020 |
| `POST /attendances/{id}/minutes/confirm` | `{ version }` | 200 versão confirmada; 409 se pendências impedirem caso de uso | FR-020–023 |
| `POST /attendances/{id}/pre-contract` | versão de ata, modelo confirmado se escolha ambígua | 201 `{ version, state: generated, gaps }`; 403 sem permissão da ação de IA; 409 sem modelo/dado/avanço | FR-005, FR-022–023 |
| `GET/POST /contract-templates` | lista/cadastro de metadados de modelo | 200/201; administrador; versões aprovadas rastreadas | FR-008, FR-022 |
| `POST /contract-templates/{id}/versions/{version}/approval` | aprovação explícita | 200 estado; administrador; 409 versão inválida | FR-008 |
| `GET/POST /opinion-templates` | lista/cadastro de metadados de modelo de parecer | 200/201; administrador; nenhum parecer é gerado na inicial | FR-008 |
| `POST /opinion-templates/{id}/versions/{version}/approval` | aprovação explícita do modelo | 200 estado; administrador; uso somente na evolução 1 | FR-008 |
| `GET/POST /checklist-templates` | lista/cadastro de lista por serviço | 200/201; administrador | FR-024 |
| `POST /checklist-templates/{id}/versions/{version}/approval` | aprovação explícita | 200 estado; administrador | FR-024 |
| `POST /attendances/{id}/checklist` | serviço e versão aprovada | 201 itens; 409 sem lista aprovada | FR-024 |
| `PATCH /attendances/{id}/checklist/items/{itemId}` | ajuste, motivo, revisão | 200 nova revisão; 403/409 | FR-024 |
| `POST /attendances/{id}/documents` | PDF, item opcional, chave idempotente | 201 metadados apenas após Storage+vínculo; 400 tipo/tamanho; 503 falha externa | FR-025 |
| `GET /attendances/{id}/documents` | ID | 200 itens/arquivos autorizados com `received/pending`, sem suficiência | FR-025–026 |
| `PATCH /attendances/{id}/documents/{documentId}` | classificação para item, motivo/revisão | 200 vínculo/histórico; 403/409 | FR-025–026 |
| `GET /attendances/{id}/documents/{documentId}/content` | ID | stream PDF privado; 404 vínculo estranho; nunca URL pública | FR-004, FR-006, FR-025 |
| `GET/PUT /notifications/preferences` | preferências por canal/evento | 200; conteúdo sem segredo | FR-028–030 |

**Nota de desenho**: `GET/POST` numa mesma célula representa duas combinações rota/verbo, cada uma com validação e teste próprios. Regras de negócio para participantes, modelos e lembretes dependem de configuração/aprovação do escritório; o contrato não inventa valores. Em operações Microsoft/IA, `202` indica processamento/pendência, não sucesso final. O cliente consulta o atendimento para o estado confirmado. Não há rota de análise de suficiência, parecer, contrato final, Clicksign ou execução nesta fase.

Na confirmação de agenda, a chave interna `Idempotency-Key` é mapeada ao `event.transactionId` do Graph. Timeout ou resposta incerta exige localizar/reconciliar o evento antes de nova tentativa. Disponibilidade consultada por `getSchedule` não reserva horário. O convite deve referenciar o evento do organizador, que contém o link Teams em `onlineMeeting.joinUrl`; a leitura posterior de transcrição requer permissão e política separadas. Ver [pesquisa](../research.md#7-integrações-e-consistência) e [contrato de acesso](access.md) para CSRF em todos os comandos.
