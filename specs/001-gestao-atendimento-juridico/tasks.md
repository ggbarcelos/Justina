---
description: "Tarefas executáveis da feature 001 — gestão do atendimento comercial e jurídico"
---

# Tasks: Gestão do atendimento comercial e jurídico

**Input**: `spec.md`, `plan.md`, `architecture.md`, `research.md`, `data-model.md`, `contracts/` e `quickstart.md` neste diretório.

**Organização**: tarefas por história e fatia vertical. `[P]` indica arquivos independentes e ausência de dependência em tarefa incompleta. Cada tarefa tem chave remota `001-Tnnn`. Toda tela das duas PWAs deve cumprir FR-044 e ser verificável pelos roteiros de SC-013. Testes são exigidos pelo plano e por `quickstart.md`; os testes de cada história precedem sua implementação e devem falhar pelo comportamento ainda ausente. Nenhuma caixa está marcada porque este documento planeja trabalho futuro.

**Planejamento**: sem capacidade ou velocity registrada para Justina, a Sprint 01 é provisória e contém somente US1, a história P1 que habilita as demais, mais sua infraestrutura bloqueadora. Estimativas, responsáveis e capacidade dependem do time; não foram inventados. A sprint começa na próxima segunda-feira após 2026-10-20. Evoluções 1–3 permanecem no Product Backlog, sem migração ou endpoint antecipado.

## Sprint 01 — 2026-10-26 — 2026-11-08 (provisória)

**Sprint Goal**: disponibilizar administração de parceiros e acessos com bloqueio real na API, versões de modelos e prova de portabilidade do núcleo. **Capacidade/estimativa**: pendentes de dados do time. **Dependências externas**: identidade inicial do administrador, catálogo de módulos e modelos aprovados pelo escritório. Caso esses insumos não cheguem, manter a história em refinamento sem declarar aceite.

### Phase 1: Setup (Shared Infrastructure)

- [ ] T001 Fixar SDK .NET 11 e versões compatíveis de ASP.NET Core, EF Core, Npgsql e xUnit em `global.json` e `Directory.Packages.props`, com gate documentado para release estável antes de produção.
- [ ] T002 Criar solução XML `Justina.slnx` e projetos `src/Justina.Api/Justina.Api.csproj`, `src/Justina.Worker/Justina.Worker.csproj`, `src/Justina.AdminCore/Justina.AdminCore.csproj`, `src/Justina.Ui.Shared/Justina.Ui.Shared.csproj`, `src/Justina.Dashboard.Client/Justina.Dashboard.Client.csproj`, `src/Justina.Partner.Client/Justina.Partner.Client.csproj` e projetos de `tests/` definidos em `plan.md`; o projeto visual compartilhado existe para renderizar a mesma administração no Justina e no host de referência, sem regra de negócio.
- [ ] T003 [P] Configurar formatação, analisadores e ignores de build/segredos em `.editorconfig`, `Directory.Build.props` e `.gitignore`.
- [ ] T004 [P] Criar Compose local isolável para dev/test com `api` e `worker` separados, Supabase self-hosted versionado, jobs `migrate`/`provision-storage` e healthchecks em `deploy/local/compose.yml` e `deploy/local/.env.example`.
- [ ] T005 Criar runner Docker de testes com banco/buckets isolados, código de saída fiel e limpeza determinística em `deploy/local/test.sh`.

### Phase 2: Foundational (Blocking Prerequisites)

- [ ] T006 Criar `JustinaDbContext`, migração inicial apenas do schema Justina e job explícito de migração em `src/Justina.Api/Infrastructure/Persistence/JustinaDbContext.cs`, `src/Justina.Api/Infrastructure/Persistence/Migrations/` e `deploy/local/compose.yml`.
- [ ] T007 [P] Configurar Minimal API, DTOs, OpenAPI, `ProblemDetails`, validação e respostas `no-store` em `src/Justina.Api/Program.cs` e `src/Justina.Api/Infrastructure/Http/ApiDefaults.cs`.
- [ ] T008 Implementar sessão por cookie host-only, login/logout, endpoint de CSRF e filtro que bloqueia comandos JSON e upload sem token válido em `src/Justina.Api/Features/Access/AuthEndpoints.cs` e `src/Justina.Api/Infrastructure/Http/CsrfEndpointFilter.cs`.
- [ ] T009 [P] Implementar autenticação de recurso e política de decisão por ação, parceiro, atendimento e usuário bloqueado em `src/Justina.Api/Infrastructure/Security/ResourceAuthorization.cs`.
- [ ] T010 [P] Implementar cliente servidor de Storage privado, proxy de bytes e provisionamento default-deny em `src/Justina.Api/Infrastructure/Storage/PrivateStorageClient.cs` e `deploy/local/provision-storage.sh`.
- [ ] T011 [P] Criar registro de eventos append-only, versão de concorrência e intenções externas idempotentes com referências a ator solicitante, ação e recurso para reautorização antes do efeito externo, sem conteúdo jurídico no payload, em `src/Justina.Api/Infrastructure/Persistence/AttendanceEvent.cs` e `src/Justina.Api/Infrastructure/Persistence/ExternalOperation.cs`.
- [ ] T012 Criar fixture HTTP/PostgreSQL/Supabase Storage local e testar isolamento, CSRF em POST/PUT/PATCH/DELETE e respostas de erro em `tests/Justina.Api.IntegrationTests/Infrastructure/JustinaWebApplicationFactory.cs` e `tests/Justina.Api.IntegrationTests/Infrastructure/SecurityPipelineTests.cs`.
- [ ] T013 Configurar proxy de mesma origem para `/api`, hosts separados e HTTPS local/remoto em `deploy/local/proxy.conf` e `deploy/remote/proxy.conf`.

### Phase 3: User Story 1 — Administrar parceiros e acessos (P1, MVP)

**Goal**: administrador gerencia parceiros, usuários, permissões e modelos versionados; acesso direto também é negado. **Independent Test**: cadastrar parceiro/usuário, reduzir escopo, bloquear usuário, testar menu, URL direta e versão de modelo; executar AdminCore em host de referência sem dependência do Justina.

- [ ] T014 [P] [US1] Escrever testes unitários xUnit de concessão limitada ao escopo do parceiro, revisão de autorização e concessões independentes por ação de IA (ata, pré-contrato e extração futura), imutabilidade de versão e aprovação/desativação de modelos em `tests/Justina.UnitTests/Access/AdministrationRulesTests.cs` e `tests/Justina.UnitTests/Access/TemplateRulesTests.cs`.
- [ ] T015 [P] [US1] Escrever testes HTTP por rota/verbo de `contracts/access.md` e das rotas administrativas de modelos em `contracts/initial-api.md`, incluindo 401/403/404, CSRF, catálogo/concessão separada por ação de IA, aprovação/versionamento de modelo e bloqueio após redução de escopo em `tests/Justina.Api.IntegrationTests/Features/Access/AccessEndpointsTests.cs` e `tests/Justina.Api.IntegrationTests/Features/Access/TemplateEndpointsTests.cs`.
- [ ] T016 [P] [US1] Criar host de referência executável com catálogo, persistência e tokens/recursos visuais próprios, preparado para receber os componentes administrativos de `Justina.Ui.Shared` sem alterar `Justina.AdminCore`; testar contratos e isolamento do núcleo em `tests/Justina.AdminCore.ReferenceHostTests/AdministrationPortabilityTests.cs`. A renderização visual completa é verificada em T025 após T023.
- [ ] T017 [US1] Definir `User`, `PartnerScope`, `PermissionGrant` e interfaces de catálogo, política, identidade e armazenamento sem dependência Justina/EF em `src/Justina.AdminCore/Administration/`.
- [ ] T018 [US1] Implementar casos de uso de parceiro, usuário, concessão, bloqueio e incremento de revisão em `src/Justina.AdminCore/Administration/AdministrationService.cs`.
- [ ] T019 [US1] Persistir parceiros, usuários, concessões e `AccessRevision` com concorrência em `src/Justina.Api/Features/Access/AccessEntities.cs` e `src/Justina.Api/Infrastructure/Persistence/Migrations/`.
- [ ] T020 [US1] Adaptar catálogo, políticas e armazenamento do Justina ao AdminCore, incluindo identificadores e concessões distintas das ações de IA de ata, pré-contrato e extração documental futura, em `src/Justina.Api/Features/Access/JustinaAdministrationAdapter.cs`.
- [ ] T021 [US1] Implementar rotas de parceiros, usuários, permissões e catálogo de `contracts/access.md` com autorização por ação/recurso em `src/Justina.Api/Features/Access/AdministrationEndpoints.cs`.
- [ ] T022 [P] [US1] Implementar modelos de contrato e parecer com versões imutáveis, aprovação/desativação e rotas administrativas de `contracts/initial-api.md` em `src/Justina.Api/Features/Access/TemplateEndpoints.cs` e `src/Justina.Api/Features/Access/TemplateEntities.cs`.
- [ ] T023 [US1] Criar componentes administrativos reutilizáveis sem regra de negócio em `src/Justina.Ui.Shared/Administration/`, consumindo contratos de interação e tokens/recursos visuais do hospedeiro sem chamar endpoints exclusivos do Justina, e integrá-los às telas de parceiros, usuários, permissões e modelos com estados acessíveis em `src/Justina.Dashboard.Client/Features/Administration/AdministrationPage.razor` e `src/Justina.Dashboard.Client/Features/Administration/TemplatePage.razor`.
- [ ] T024 [US1] Integrar sessão, menus autorizados e bloqueio de navegação direta nas duas áreas em `src/Justina.Dashboard.Client/App.razor` e `src/Justina.Partner.Client/App.razor`, mantendo a API como autoridade.
- [ ] T025 [US1] Validar a história com teste de acesso entre parceiros e navegação por teclado em `tests/Justina.Pwa.BrowserTests/Access/AccessJourneyTests.cs`; renderizar a UI administrativa no host de referência e verificar em navegador a aplicação de seus tokens, componentes e identidade visual sem cópia ou alteração do núcleo em `tests/Justina.Pwa.BrowserTests/Access/ReferenceHostVisualTests.cs`.

## Product Backlog (sem sprint)

### Phase 4: User Story 2 — Registrar e distribuir o lead (P1, entrega inicial)

**Goal**: registrar lead, abrir atendimento e atribuir comercial manualmente ou por rodízio configurado. **Independent Test**: lead válido/inválido, arquivo inicial, atribuição manual, rodízio com/sem comercial elegível e acesso temporário restrito à etapa.

- [ ] T026 [P] [US2] Escrever testes unitários xUnit para validação e invariantes da atribuição manual/rodízio, inclusive ausência de comercial elegível e concorrência, em `tests/Justina.UnitTests/Leads/AssignmentRulesTests.cs`; escrever testes HTTP por rota/verbo de lead, fila, atribuição e envio/consulta autorizada de PDF inicial sem item de lista, incluindo validação de assinatura/MIME/tamanho, vínculo ao atendimento, Storage privado e falha parcial, em `tests/Justina.Api.IntegrationTests/Features/Leads/LeadFlowTests.cs` e `tests/Justina.Api.IntegrationTests/Features/Documents/InitialDocumentTests.cs`.
- [ ] T027 [P] [US2] Escrever testes unitários xUnit de expiração, uso único e isolamento do acesso temporário por atendimento/etapa em `tests/Justina.UnitTests/ClientAccess/ClientAccessGrantRulesTests.cs`; escrever testes HTTP por rota/verbo de emissão/resgate com e-mail validado e recusas em `tests/Justina.Api.IntegrationTests/Features/ClientAccess/ClientAccessTests.cs`.
- [ ] T028 [US2] Persistir `Lead`, `Attendance`, `AssignmentPolicy`, `AssignmentEvent`, `ClientAccessGrant` e o registro básico de `Document` com item de lista opcional e vínculo ao atendimento, com migração em `src/Justina.Api/Features/Leads/LeadEntities.cs`, `src/Justina.Api/Features/Documents/DocumentEntities.cs` e `src/Justina.Api/Infrastructure/Persistence/Migrations/`.
- [ ] T029 [US2] Implementar registro, fila, detalhe, histórico, atribuição manual e rodízio transacional em `src/Justina.Api/Features/Leads/LeadEndpoints.cs` e `src/Justina.Api/Features/Leads/AssignmentHandlers.cs`; implementar `POST/GET /attendances/{id}/documents` para PDF inicial sem item, com autorização por atendimento, validação de assinatura/MIME/tamanho, vínculo persistido após Storage privado, idempotência e reconciliação de falha parcial em `src/Justina.Api/Features/Documents/InitialDocumentHandler.cs` e `src/Justina.Api/Features/Documents/DocumentEndpoints.cs`.
- [ ] T030 [US2] Implementar emissão por e-mail, hash, resgate e sessão limitada do acesso temporário em `src/Justina.Api/Features/ClientAccess/ClientAccessEndpoints.cs`.
- [ ] T031 [US2] Criar jornada web própria e online para registro de lead, validação por acesso temporário e envio de PDF inicial após validação do e-mail do cliente em `src/Justina.Api/Features/ClientAccess/ClientLeadPage.cs` e `src/Justina.Api/Features/ClientAccess/ClientJourneyEndpoints.cs`.
- [ ] T032 [US2] Criar fila comercial, filtros, detalhe com vínculo dos PDFs iniciais, atribuição e estado textual em `src/Justina.Dashboard.Client/Features/Leads/LeadQueue.razor` e `src/Justina.Dashboard.Client/Features/Leads/AttendanceDetail.razor`.
- [ ] T033 [US2] Criar entrada de lead, envio de PDF inicial e consulta autorizada do vínculo do arquivo na área parceira em `src/Justina.Partner.Client/Features/Leads/PartnerLeadPage.razor`.
- [ ] T034 [US2] Avisar responsável após atribuição confirmada sem vazar conteúdo no aviso em `src/Justina.Api/Features/Notifications/AssignmentNotificationHandler.cs`.

### Phase 5: User Story 3 — Agendar e reagendar a reunião (P1, entrega inicial)

**Goal**: consultar disponibilidade real, confirmar evento Outlook com link Teams e reagendar com histórico. **Independent Test**: opção válida/conflitante, idempotência sob timeout, convite a todos os participantes e bloqueio de acesso temporário inválido.

- [ ] T035 [P] [US3] Escrever testes unitários xUnit para revalidação do horário, estado de confirmação e idempotência em `tests/Justina.UnitTests/Scheduling/SchedulingRulesTests.cs`; escrever testes HTTP por rota/verbo de agenda, conflito 409, retry idempotente e falha Graph sem confirmação em `tests/Justina.Api.IntegrationTests/Features/Scheduling/SchedulingTests.cs`.
- [ ] T036 [P] [US3] Escrever teste de Graph em tenant de homologação para `getSchedule`, evento Teams e reagendamento; verificar evento, participantes e convite/atualização com horário e link válido nas caixas de teste de cada destinatário em até 5 minutos, registrando falhas de entrega, em `tests/Justina.Api.IntegrationTests/External/GraphCalendarTests.cs`.
- [ ] T037 [US3] Persistir `Meeting`, `MeetingRevision` e `Participant` com IDs Graph e UTC/timezone em `src/Justina.Api/Features/Scheduling/MeetingEntities.cs` e `src/Justina.Api/Infrastructure/Persistence/Migrations/`.
- [ ] T038 [US3] Implementar adaptador Graph de `getSchedule`, evento `isOnlineMeeting`, `transactionId`, reconciliação e atualização em `src/Justina.Api/Infrastructure/Microsoft365/GraphCalendarAdapter.cs`.
- [ ] T039 [US3] Implementar opções, confirmação, reagendamento e alteração de participantes com revalidação e histórico em `src/Justina.Api/Features/Scheduling/SchedulingEndpoints.cs`.
- [ ] T040 [US3] Criar jornada online de escolha de horário por acesso temporário em `src/Justina.Api/Features/ClientAccess/SchedulingPage.cs`.
- [ ] T041 [US3] Criar painel comercial de alternativas e estado de convite em `src/Justina.Dashboard.Client/Features/Scheduling/MeetingSchedule.razor`.
- [ ] T042 [US3] Registrar aviso de ausência de resposta e falha de convite sem avançar estado em `src/Justina.Api/Features/Notifications/MeetingNotificationHandler.cs`.

### Phase 6: User Story 4 — Conferir a ata e gerar o pré-contrato (P1, entrega inicial)

**Goal**: registrar ocorrência/autorização, produzir ou escrever ata, conferir campos e gerar minuta apenas `generated`. **Independent Test**: transcrição real com autorização vigente versus ausente/revogada, ata manual, dado ambíguo, permissão por ação de IA, modelo único/ambíguo/inexistente e reunião sem avanço. **Pré-requisito da geração automática em T043 e T045–T048**: política do escritório aprovada para papéis autorizadores e destino de artefatos derivados após revogação; até lá, manter apenas ata manual. **Pré-requisito de T044 e T049**: matriz de compatibilidade de modelos aprovada pelo negócio, sem inventar critérios de seleção.

- [ ] T043 [P] [US4] Escrever testes unitários xUnit para escopo da autorização por reunião/fonte/finalidade, ator/papel verificado, evidência, revogação, ausência de política aprovada, permissão específica para gerar ata, origem, confirmação humana, versões e campos pendentes em `tests/Justina.UnitTests/Minutes/MinuteRulesTests.cs`; escrever testes HTTP por rota/verbo de ocorrência, registro/revogação de autorização, conteúdo e ata manual/automática, incluindo 403 sem permissão de IA e 409 sem autorização vigente, e teste do worker que revoga autorização/permissão após enfileirar e antes da execução sem enviar conteúdo à IA, em `tests/Justina.Api.IntegrationTests/Features/Minutes/MinutesTests.cs` e `tests/Justina.Api.IntegrationTests/Infrastructure/WorkerAuthorizationTests.cs`.
- [ ] T044 [P] [US4] Escrever testes unitários xUnit para seleção conforme a matriz de compatibilidade aprovada, ausência/ambiguidade de modelo ou dado de escolha, permissão específica da ação de IA, lacunas e estado apenas `generated` em `tests/Justina.UnitTests/PreContracts/PreContractRulesTests.cs`; cobrir cada rota/verbo de pré-contrato, inclusive 403 sem permissão e ausência de chamada à IA, em `tests/Justina.Api.IntegrationTests/Features/PreContracts/PreContractTests.cs`.
- [ ] T045 [US4] Persistir ocorrência, autorização versionada com ator/papel, evidência, reunião, fonte, finalidade, estado/revogação, conteúdo, `MinuteVersion`/`MinuteField` e `PreContractVersion` com proveniência em `src/Justina.Api/Features/Minutes/MinutesEntities.cs` e `src/Justina.Api/Infrastructure/Persistence/Migrations/`.
- [ ] T046 [US4] Implementar coleta Graph de transcrição efetivamente produzida e registro de origem, com pendência quando indisponível em `src/Justina.Api/Infrastructure/Microsoft365/GraphTranscriptAdapter.cs`.
- [ ] T047 [US4] Implementar proposta de ata via IA somente após revalidar autorização vigente por reunião/fonte/finalidade e permissão da ação de IA no handler e no worker imediatamente antes do envio externo, sem chamar a integração se qualquer verificação falhar nem confirmar campos automaticamente, em `src/Justina.Api/Features/Minutes/GenerateMinutesHandler.cs`, `src/Justina.Api/Infrastructure/Ai/MinutesAiAdapter.cs` e `src/Justina.Worker/Program.cs`.
- [ ] T048 [US4] Implementar rotas de ocorrência, registro/revogação auditável de autorização por papel habilitado em política aprovada, conteúdo, ata manual, correção e confirmação versionada; bloquear novos processamentos após revogação e manter a geração automática desabilitada enquanto a política estiver pendente, em `src/Justina.Api/Features/Meetings/MeetingOccurrenceEndpoints.cs` e `src/Justina.Api/Features/Minutes/MinutesEndpoints.cs`.
- [ ] T049 [US4] Implementar seleção de modelo aprovado conforme matriz de compatibilidade aprovada, escolha humana se ambígua, verificação da permissão própria da ação de IA no handler antes da integração e geração da minuta só com dados confirmados em `src/Justina.Api/Features/PreContracts/GeneratePreContractHandler.cs`.
- [ ] T050 [US4] Criar editor de ata com fonte/estado por campo e geração de minuta com lacunas visíveis em `src/Justina.Dashboard.Client/Features/Minutes/MinutesReview.razor` e `src/Justina.Dashboard.Client/Features/PreContracts/PreContractPage.razor`.
- [ ] T051 [US4] Validar Graph/Teams no tenant de teste e manter ata manual quando não houver artefato/autorização em `tests/Justina.Api.IntegrationTests/External/GraphTranscriptTests.cs`.

### Phase 7: User Story 5 — Solicitar e acompanhar documentos (P1, entrega inicial)

**Goal**: lista aprovada e ajustável, upload PDF privado e estado recebido/pendente sem suficiência. **Independent Test**: lista aprovada/ausente, ajuste auditado, PDF válido/inválido, arquivo anterior à lista, download autorizado e parceiro estranho.

- [ ] T052 [P] [US5] Escrever testes unitários xUnit para lista aprovada, ajuste autorizado, classificação e distinção entre recebimento e suficiência em `tests/Justina.UnitTests/Documents/ChecklistRulesTests.cs`; cobrir cada rota/verbo de modelos de lista, ajuste, upload, classificação e download entre parceiros em `tests/Justina.Api.IntegrationTests/Features/Documents/DocumentsTests.cs`.
- [ ] T053 [P] [US5] Escrever contrato de upload/download privado no Supabase local e falha parcial em `tests/Justina.Api.IntegrationTests/External/PrivateStorageTests.cs`.
- [ ] T054 [US5] Persistir versões aprovadas de lista, itens e ajustes; ampliar o `Document` criado em T028 com revisões e associação opcional ao item para classificar PDFs anteriores à lista, com migração em `src/Justina.Api/Features/Documents/DocumentEntities.cs` e `src/Justina.Api/Infrastructure/Persistence/Migrations/`.
- [ ] T055 [US5] Implementar administração da lista por serviço, aprovação de versão e geração/ajuste auditado antes de envio em `src/Justina.Api/Features/Documents/ChecklistEndpoints.cs`.
- [ ] T056 [US5] Ampliar o upload PDF validado de T029 para itens da lista, preservando objeto privado, vínculo e reconciliação de órfãos; implementar classificação de arquivo inicial e download reautorizado em `src/Justina.Api/Features/Documents/DocumentEndpoints.cs`.
- [ ] T057 [US5] Criar tela parceira móvel de itens pendentes/recebidos e upload online em `src/Justina.Partner.Client/Features/Documents/PartnerDocuments.razor`.
- [ ] T058 [US5] Criar acompanhamento comercial, classificação posterior e ajuste de lista em `src/Justina.Dashboard.Client/Features/Documents/DocumentChecklist.razor`.
- [ ] T059 [US5] Enviar aviso genérico ao parceiro após lista efetivamente enviada, preservando pendência em falha em `src/Justina.Api/Features/Notifications/ChecklistNotificationHandler.cs`.

### Phase 8: User Story 9 — Consultar resumos na PWA instalada (P1, entrega inicial)

**Goal**: ambas as PWAs instalam, abrem shell offline e guardam somente resumos mínimos criptografados mediante opt-in. **Independent Test**: publicar/instalar as duas origens, inspecionar caches, testar opt-in, 24 h, logout, troca de conta, revogação offline/online, atualização interrompida e acessibilidade.

- [ ] T060 [P] [US9] Escrever testes de navegador para instalação, cache, fallback, atualização e versão antiga nas duas origens em `tests/Justina.Pwa.BrowserTests/Installation/PwaLifecycleTests.cs`.
- [ ] T061 [P] [US9] Escrever testes unitários xUnit para elegibilidade de campos, expiração de 24 h e revisão de autorização em `tests/Justina.UnitTests/OfflineSummaries/OfflineSummaryPolicyTests.cs`; escrever testes de navegador para opt-in, ciphertext sem referência do servidor persistida, TTL, segredo, revogação, logout, troca de conta e falha IndexedDB em `tests/Justina.Pwa.BrowserTests/Offline/OfflineSummaryTests.cs`.
- [ ] T062 [US9] Escrever primeiro testes HTTP por rota/verbo de `GET /offline-summaries`, `GET /client-policy` e comandos com cliente abaixo da versão mínima (426) em `tests/Justina.Api.IntegrationTests/Features/OfflineSummaries/OfflineSummaryEndpointsTests.cs`; depois implementar payload mínimo com alias estável, revisão de autorização e filtro de versão em `src/Justina.Api/Features/OfflineSummaries/OfflineSummaryEndpoints.cs` e `src/Justina.Api/Infrastructure/Http/ClientVersionFilter.cs`.
- [ ] T063 [P] [US9] Configurar manifesto, ícones, registro e worker publicado com allowlist de shell e bypass de API/auth/arquivos no dashboard em `src/Justina.Dashboard.Client/wwwroot/manifest.webmanifest` e `src/Justina.Dashboard.Client/wwwroot/service-worker.published.js`.
- [ ] T064 [P] [US9] Configurar manifesto, ícones, registro e worker publicado isolado com as mesmas restrições no parceiro em `src/Justina.Partner.Client/wwwroot/manifest.webmanifest` e `src/Justina.Partner.Client/wwwroot/service-worker.published.js`.
- [ ] T065 [US9] Implementar Web Crypto AES-GCM/IndexedDB com segredo só em memória e envelope versionado em `src/Justina.Dashboard.Client/wwwroot/js/offline-summary-store.js` e `src/Justina.Partner.Client/wwwroot/js/offline-summary-store.js`.
- [ ] T066 [US9] Criar consentimento, desbloqueio, expiração/limpeza e revalidação antes de exibir resumo nas duas áreas em `src/Justina.Dashboard.Client/Features/Offline/OfflineSummaryPage.razor` e `src/Justina.Partner.Client/Features/Offline/OfflineSummaryPage.razor`.
- [ ] T067 [US9] Criar instrução de instalação, aviso de conexão/atualização e bloqueio de comando offline com operação por teclado, foco visível, estados e erros identificáveis por texto/leitor de tela nas duas áreas em `src/Justina.Dashboard.Client/Shared/PwaStatus.razor` e `src/Justina.Partner.Client/Shared/PwaStatus.razor`.
- [ ] T068 [US9] Testar publicação real e inspecionar `service-worker-assets.js` e Cache API de cada PWA em `tests/Justina.Pwa.BrowserTests/Installation/PublishedAssetsTests.cs`.

### Phase 9: User Story 6 — Analisar documentos e aprovar parecer (P2, evolução 1)

**Goal**: jurídico confere suficiência e extração, cruza dados e aprova versão apresentável. **Independent Test**: PDF texto/imagem, complemento, divergência da ata e bloqueio de parecer não aprovado.

- [ ] T069 [US6] Escrever testes unitários xUnit para suficiência, liberação prévia do PDF, permissão específica da ação de IA de extração, confirmação/rejeição de dados e invalidação de aprovação após nova versão em `tests/Justina.UnitTests/LegalReview/LegalReviewRulesTests.cs`; após T070, cobrir cada rota/verbo de conferência, extração e parecer no pipeline real, inclusive 403 sem permissão de IA e ausência de envio do documento à integração, em `tests/Justina.Api.IntegrationTests/Features/LegalReview/LegalReviewTests.cs`.
- [ ] T070 [US6] Definir contratos HTTP desta evolução antes de rotas, com erros, pré-condições de `contracts/future-boundaries.md` e 403 para extração sem permissão específica da ação de IA, em `specs/001-gestao-atendimento-juridico/contracts/legal-review-api.md`.
- [ ] T071 [US6] Persistir `DocumentReview`, `ExtractedFact`, `OpinionVersion` e `LegalApproval` com migração própria em `src/Justina.Api/Features/LegalReview/LegalReviewEntities.cs` e `src/Justina.Api/Infrastructure/Persistence/Migrations/`.
- [ ] T072 [US6] Implementar conferência/suficiência, pedido de complemento e liberação de documento em `src/Justina.Api/Features/LegalReview/DocumentReviewEndpoints.cs`.
- [ ] T073 [US6] Implementar extração de PDF texto/imagem somente após revalidar no handler a permissão da ação de IA e a liberação jurídica do recurso, sem enviar documento não autorizado à integração, com origem por trecho e correção/rejeição jurídica em `src/Justina.Api/Features/LegalReview/ExtractDocumentFactsHandler.cs`.
- [ ] T074 [US6] Implementar cruzamento com ata, parecer por modelo aprovado e aprovação de versão específica em `src/Justina.Api/Features/LegalReview/OpinionEndpoints.cs`.
- [ ] T075 [US6] Criar telas jurídicas de documentos, divergências e revisão/aprovação de parecer em `src/Justina.Dashboard.Client/Features/LegalReview/LegalReviewPage.razor`.

### Phase 10: User Story 7 — Responder à proposta e assinar (P2, evolução 2)

**Goal**: resposta vinculada à versão, contrato final aprovado, Clicksign e caso só após todas as assinaturas. **Independent Test**: recusa, ajuste, mudança de escopo, acesso temporário inválido, contrato incompleto, nova versão e assinatura faltante.

- [ ] T076 [US7] Escrever testes unitários xUnit para resposta vinculada à versão, retorno por mudança de escopo, completude/aprovação do contrato, lembrete a signatário pendente e bloqueio do caso sem todas as assinaturas em `tests/Justina.UnitTests/Contracting/ContractingRulesTests.cs`; após T077, cobrir cada rota/verbo de resposta, negociação, contrato final, assinatura e lembrete, incluindo destinatário, repetição e falha de envio, no pipeline real em `tests/Justina.Api.IntegrationTests/Features/Contracting/ContractingTests.cs`.
- [ ] T077 [US7] Após aprovação pelo negócio da matriz de campos obrigatórios e signatários por tipo de contrato, definir contratos HTTP, eventos Clicksign, matriz de pré-condições e mecanismo de solicitação de lembrete com política de frequência aprovada em `specs/001-gestao-atendimento-juridico/contracts/contracting-api.md`.
- [ ] T078 [US7] Persistir apresentação, resposta, contrato final, aprovação, signatários, eventos e caso com migração própria em `src/Justina.Api/Features/Contracting/ContractingEntities.cs` e `src/Justina.Api/Infrastructure/Persistence/Migrations/`.
- [ ] T079 [US7] Implementar apresentação de parecer aprovado e resposta do cliente sob acesso temporário da etapa em `src/Justina.Api/Features/Contracting/ProposalResponseEndpoints.cs`.
- [ ] T080 [US7] Implementar recusa/ajuste e retorno à revisão jurídica ou documental conforme mudança de escopo em `src/Justina.Api/Features/Contracting/NegotiationHandler.cs`.
- [ ] T081 [US7] Implementar complementação rastreável do pré-contrato, completude e aprovação jurídica versionada em `src/Justina.Api/Features/Contracting/FinalContractEndpoints.cs`.
- [ ] T082 [US7] Implementar envio idempotente à Clicksign, webhook validado, acompanhamento de cada assinatura, solicitação e rastreio de lembretes aos signatários pendentes conforme contrato e política aprovada, e bloqueio de caso incompleto em `src/Justina.Api/Infrastructure/Signing/ClicksignAdapter.cs` e `src/Justina.Api/Features/Contracting/SignatureEndpoints.cs`.
- [ ] T083 [US7] Abrir caso e arquivar contrato assinado somente após todas as confirmações em `src/Justina.Api/Features/Contracting/OpenLegalCaseHandler.cs`.
- [ ] T084 [US7] Criar jornada online de resposta do cliente e painel interno de contrato/assinaturas em `src/Justina.Api/Features/ClientAccess/ProposalPage.cs` e `src/Justina.Dashboard.Client/Features/Contracting/ContractingPage.razor`.

### Phase 11: User Story 8 — Iniciar e acompanhar o serviço (P3, evolução 3)

**Goal**: executar tarefas humanas após caso aberto e comunicar áreas internas com indicadores derivados. **Independent Test**: caso aberto cria tarefas/avisos; atualização de pendência aparece no histórico e indicadores sem simular prestação jurídica.

- [ ] T085 [US8] Escrever testes unitários xUnit para pré-condição de caso aberto, criação de tarefas, transições e indicadores derivados de eventos em `tests/Justina.UnitTests/Execution/ExecutionRulesTests.cs`; após T086, cobrir cada rota/verbo de tarefas, avisos e indicadores no pipeline real em `tests/Justina.Api.IntegrationTests/Features/Execution/ExecutionTests.cs`.
- [ ] T086 [US8] Definir contratos HTTP da execução e indicadores a partir de eventos reais em `specs/001-gestao-atendimento-juridico/contracts/execution-api.md`.
- [ ] T087 [US8] Persistir `ExecutionTask`, `DepartmentNotice` e eventos de execução com migração própria em `src/Justina.Api/Features/Execution/ExecutionEntities.cs` e `src/Justina.Api/Infrastructure/Persistence/Migrations/`.
- [ ] T088 [US8] Implementar criação/atualização de tarefas, avisos a financeiro/controladoria e consultas de indicadores em `src/Justina.Api/Features/Execution/ExecutionEndpoints.cs`.
- [ ] T089 [US8] Criar painel de tarefas, pendências e indicadores derivados em `src/Justina.Dashboard.Client/Features/Execution/ExecutionPage.razor`.

### Phase 12: Polish & Cross-Cutting Concerns

- [ ] T090 Revisar permissões, `no-store`, segredos, logs e falhas de integrações em `src/Justina.Api/Infrastructure/Security/ResourceAuthorization.cs` e `src/Justina.Api/Program.cs`.
- [ ] T091 Validar retenção provisória sem expurgo automático e autorização contínua de reunião/ata/PDF em `tests/Justina.Api.IntegrationTests/Infrastructure/RetentionTests.cs`.
- [ ] T092 Escrever primeiro testes unitários xUnit de preferência, idempotência e repetição em `tests/Justina.UnitTests/Notifications/NotificationRulesTests.cs`, testes HTTP por rota/verbo de `GET/PUT /notifications/preferences` em `tests/Justina.Api.IntegrationTests/Features/Notifications/NotificationEndpointsTests.cs` e teste integrado de reinício do worker com intenção pendente sem envio duplicado em `tests/Justina.Api.IntegrationTests/Infrastructure/WorkerRecoveryTests.cs`; depois completar notificações genéricas push/Teams, preferências, tentativas e falhas rastreáveis em `src/Justina.Api/Features/Notifications/NotificationEndpoints.cs`, `src/Justina.Api/Infrastructure/Messaging/NotificationDispatcher.cs` e `src/Justina.Worker/Program.cs`.
- [ ] T093 Configurar imagens imutáveis de API e worker e Compose remoto de API, worker, duas PWAs e proxy; criar job de provisionamento e verificar buckets privados e políticas `default deny` por ambiente antes de liberar tráfego; documentar migração, backup e rollback e validar restauração de banco e Storage antes da produção em `deploy/remote/compose.yml`, `deploy/remote/provision-storage.sh` e `deploy/remote/README.md`.
- [ ] T094 Executar e registrar os cenários de `quickstart.md` da entrega inicial, inclusive gates externos, SC-001–SC-006 e SC-010–SC-013; para SC-013, registrar por fluxo essencial e público o teste com teclado e leitor de tela, dispositivo/navegador, resultado e impedimentos; registrar protocolos de piloto de SC-001 e SC-006 com participantes, tempos e evidência individual de sucesso/falha; medir latência dos fluxos principais, tamanho do download inicial de cada PWA e tempo de instalação, com ambiente, dispositivo, navegador e método de medição, sem antecipar SLOs numéricos, em `specs/001-gestao-atendimento-juridico/quickstart.md`.
- [ ] T095 [US6] Executar e registrar os cenários de `quickstart.md` da evolução 1, incluindo SC-007 e piloto supervisionado de SC-009 com cópia de teste do parecer aprovado, participantes, tempos e evidência individual de sucesso/falha, sem liberar apresentação ao cliente no produto, em `specs/001-gestao-atendimento-juridico/quickstart.md`.
- [ ] T096 [US7] Executar e registrar os cenários de `quickstart.md` da evolução 2, incluindo SC-008, recusa, negociação, aprovação final, assinaturas exigidas e bloqueio de caso incompleto, em `specs/001-gestao-atendimento-juridico/quickstart.md`.
- [ ] T097 [US8] Executar e registrar os cenários de `quickstart.md` da evolução 3, incluindo tarefas após abertura do caso, avisos a financeiro/controladoria, pendências e indicadores derivados de eventos, em `specs/001-gestao-atendimento-juridico/quickstart.md`.

## Dependencies & Execution Order

- Setup T001–T005 precede Foundational T006–T013. A fundação bloqueia todas as histórias.
- US1 precede US2 por cadastro/escopo e US9 por revisão de autorização. US2 inclui o envio e a consulta do PDF inicial sem lista, necessários ao seu aceite independente; US5 amplia o mesmo documento para listas e classificação posterior. US2 precede US3 e US5; US3 precede US4. US5 e US4 alimentam US6. US6 precede US7, que precede US8. US9 pode avançar após US1 e endpoints de resumo, usando atendimentos de teste; deve estar pronta na entrega inicial.
- T092 é cross-cutting da entrega inicial e deve ser concluída antes do aceite integrado de US2–US5; seus avisos específicos permanecem nas histórias. O teste de reinício verifica o worker real do Compose de T004. T091 e T093 são gates da entrega inicial; T094 valida essa entrega após US2–US5 e US9. T095 depende de US6, T096 de US7 e T097 de US8; cada validação conserva evidência e estado próprios, sem antecipar evoluções.
- T044 e T049 dependem da matriz de compatibilidade de modelos aprovada. Na evolução 2, T077 depende da matriz de campos obrigatórios e signatários aprovada pelo negócio.
- T070 precede a parte HTTP de T069; T077 precede a parte HTTP de T076; T086 precede a parte HTTP de T085. Os testes unitários dessas tarefas podem começar em paralelo à definição do contrato. Em cada história, testes precedem modelos/handlers/rotas/UI; arquivos `Migrations/` são serializados entre histórias para evitar conflitos. Testes externos Graph/IA/Clicksign usam sandbox e adaptadores determinísticos na suíte padrão.

## Parallel Execution Examples

- **US1**: T014, T015 e T016 podem começar em paralelo; T022 pode correr após a fundação em arquivo próprio, enquanto T017–T021 seguem sua sequência.
- **US2**: T026 e T027 são independentes; após T028, T029 e T030 tratam fatias distintas, com T031–T034 integrando as jornadas. O PDF inicial de T029 usa o Storage de T010 e antecede a ampliação documental de US5.
- **US3**: T035 e T036 cobrem API determinística e Graph sandbox em paralelo; T037–T039 antecedem T040–T042.
- **US4**: T043 e T044 são independentes; T046 depende do tenant/autorização e T047–T050 dependem da persistência T045.
- **US5**: T052 e T053 cobrem contratos HTTP e Storage em paralelo; T054–T056 antecedem telas T057–T058.
- **US9**: T060 e T061 podem começar em paralelo; T063 e T064 alteram origens diferentes; T062 e T065–T068 completam a integração.
- **US6**: a parte unitária de T069 pode começar com T070 em arquivos distintos; a parte HTTP de T069 depende de T070; T071–T074 precedem T075.
- **US7**: a parte unitária de T076 pode começar com T077 em arquivos distintos após aprovação da matriz do negócio; a parte HTTP de T076 depende de T077; T078–T083 precedem T084.
- **US8**: a parte unitária de T085 pode começar com T086 em arquivos distintos; a parte HTTP de T085 depende de T086; T087–T088 precedem T089.

## Implementation Strategy

1. **MVP**: Setup + Foundational + US1; validar independentemente e revisar capacidade/estimativa antes de comprometer novas histórias.
2. **Entrega inicial incremental**: US2 → US3 → US4, com US5 após US2 e US9 após US1; concluir notificações, retenção, publicação e validação comum. Cada história só muda para Done após critérios e DoD comprovados.
3. **Evoluções**: US6, depois US7, depois US8; detalhar contratos e migrações apenas na respectiva evolução. O Product Backlog conserva as três evoluções sem sprint até replanejamento.
4. **Sprint provisória**: início 2026-10-26, fim inclusivo 2026-11-08; capacidade, pontos e responsáveis permanecem pendentes. Não mover novas histórias para a sprint iniciada sem autorização.
