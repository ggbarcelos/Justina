# Arquitetura da feature 001 — atendimento comercial e jurídico

**Fonte funcional**: [spec.md](spec.md) · **Plano**: [plan.md](plan.md) · **Constituição**: [../../.specify/memory/constitution.md](../../.specify/memory/constitution.md) · **Convenção global**: `/Users/banana/.codex/memories/vertical-slice-conventions.md`.

## Alcance e fronteiras

US1–US5 e US9 compõem a entrega inicial. US6 (análise e parecer), US7 (contratação) e US8 (execução) têm limites previstos, sem endpoint operacional prematuro. A arquitetura agrupa casos de uso por fatias, atravessando UI/API/aplicação/persistência, mas preserva cada runtime e nível de confiança. O acesso é exclusivo da equipe interna e de parceiros comerciais; cliente final não possui conta nem jornada própria. `Attendance.PartnerId` é obrigatório desde a criação; `CreatedByUserId` identifica quem registrou, inclusive ao agir em nome do parceiro.

```text
Browser dashboard (Blazor WASM)      Browser parceiros (Blazor WASM)
       | /api mesma origem                   | /api mesma origem
       +------------- proxy HTTPS ----------+
                         |
                Justina.Api / Minimal API       Justina.Worker
                 endpoint -> handler direto    intenções/retries
                         \                     /
                         domínio + EF Core + adaptadores
            /        |         |         \
       PostgreSQL  Storage   Graph/Teams    IA
       Supabase    Supabase   Outlook       servidor
```

O cliente só conhece DTOs e endpoints. Componentes Blazor não contêm invariantes, `DbContext`, SQL, chave de Storage ou segredo de terceiros. Endpoint autentica, valida sintaxe/DTO e delega; handler valida autorização de recurso, executa regra de domínio/aplicação, persiste e solicita efeitos externos. Erros retornam `ProblemDetails` sem detalhes internos. Um mediador não é necessário: cada endpoint conhece seu único handler e não há pipeline de despacho compartilhado que justifique biblioteca adicional.

## Fatias e propriedade

| Fase/fatia | Entrada e handler direto | Dados próprios e efeitos |
| --- | --- | --- |
| Inicial — Access | `Access/ProvisionUser`, `ActivateAccount`, `Login`, `Logout`, `RevokeSession`, administração e modelos | AdminCore mantém regras genéricas; Identity/EF, SMTP, cookies e bootstrap ficam no hospedeiro; convites não concedem acesso a atendimentos nem autenticam cliente final; permissões e modelos conservam versão e autoria |
| Inicial — Leads | `Leads/Register`, `Assign`, `List`, `Get`; handler por verbo/caso | Lead e atendimento com parceiro obrigatório e autoria distinta do vínculo; histórico e regra manual/rodízio; aviso após atribuição |
| Inicial — fronteira do cliente final | Sem rota ou página na Justina | Contatos, horário combinado e resposta obtidos externamente são registrados por usuários autorizados; participação no Teams e assinatura na Clicksign não concedem login |
| Inicial — Scheduling | `Scheduling/Options`, `RequestMeeting`, `GetOperation`, `RequestReschedule`, worker de execução/reconciliação | OrganizerSchedule, reservas atual/proposta e operação durável; Graph getSchedule/calendarView/event; intenção não equivale a confirmação; ator, vínculo e autorização são revalidados |
| Inicial — Meetings/Minutes | `Meetings/RecordOccurrence`, `RecordContentAuthorization`, `RevokeContentAuthorization`, `AttachContent`; `Minutes/Generate`, `SaveManual`, `Confirm` | Autorização versionada por ator/papel verificado, reunião, fonte e finalidade; transcrição somente se realmente produzida e acessível por Graph; IA apenas com autorização vigente e permissão da ação; versões e trilha de auditoria |
| Inicial — PreContracts | `PreContracts/Generate` no worker e `Resume` na API | Intenção única por versão confirmada da ata; permissão própria da ação de IA, seleção de modelo ativo/aprovado, escolha humana quando ambígua e retomada sem duplicar minuta; estado final: `generated` |
| Inicial — Documents | `Documents/GenerateChecklist`, `AdjustChecklist`, `SendChecklist`, `Upload`, `Classify`, `List`, `Download` | Lista `draft` interna; envio publica revisão `sent` e intenção de aviso na mesma transação; itens/metadados EF, PDF em Storage privado, sem suficiência automática |
| Inicial — Notifications | `Preferences`, `RegisterPushSubscription`, `RevokePushSubscription`, handlers de envio/reconciliação | Preferências, inscrições por origem/usuário, VAPID e tentativas; SMTP de identidade é adaptador específico; push/Teams operacionais usam payload genérico; `accepted` não é prova de entrega |
| Inicial — OfflineSummaries | `OfflineSummaries/GetAuthorized` | DTO mínimo e versão de autorização; consentimento e conteúdo cifrado ficam no navegador, sem coleção de documentos |
| Evolução 1 — LegalReview | Futuros handlers de suficiência, extração, parecer e aprovação | Extração exige permissão própria da ação de IA e conferência jurídica; não incluído na API inicial |
| Evolução 2 — Contracting | Futuros handlers de registro autorizado da resposta externa, contrato final, Clicksign, assinaturas e caso | Só depois do parecer aprovado; não incluído na API inicial |
| Evolução 3 — Execution | Futuros handlers de tarefas e indicadores | Só após caso aberto; não incluído na API inicial |

Cada fatia concentra DTO, validação e handler; consultas EF específicas permanecem na fatia ou em sua persistência interna. Entidades agregadas podem ser compartilhadas como domínio estável, sem chamada de handler de outra fatia. `DbContext` é injetado no handler ou adaptador; nunca em endpoint ou componente. Transações locais abrangem mudanças do banco; efeitos Graph/Storage/push usam intenção persistida, idempotência e reconciliação, pois transação distribuída não está disponível.

`Justina.Worker` executa intenções externas persistidas e tentativas de notificação usando os casos de uso e adaptadores do hospedeiro, sem expor HTTP nem duplicar regra de negócio. O projeto worker referencia o assembly `Justina.Api` para reutilizar essas fatias e sua configuração de infraestrutura sem iniciar o host HTTP; a API não referencia o worker. A intenção guarda referências ao ator, ação e recurso, sem conteúdo jurídico no payload; a permissão e a autorização de uso são revalidadas antes do efeito externo. Seleção de trabalho, marcação de tentativa, idempotência, repetição com limite e registro de falha precisam sobreviver ao reinício do processo. API e worker compartilham a persistência do hospedeiro; o Compose local e remoto iniciam ambos e o teste de integração reinicia o worker com trabalho pendente para verificar processamento sem duplicação.

O adaptador Graph da agenda usa permissão de aplicação aprovada para o calendário do organizador. O caso de uso admite antes uma reserva conforme `contracts/scheduling.md` e o worker revalida disponibilidade imediatamente antes de criar o `event` com `isOnlineMeeting=true` e `onlineMeetingProvider=teamsForBusiness`; guarda `event.id` e `event.onlineMeeting.joinUrl`. A chave idempotente interna corresponde ao `event.transactionId` e a reconciliação consulta o evento quando a resposta do Graph é incerta. Ler transcrições é uma capacidade separada: confirmar a autorização vigente para reunião, fonte e finalidade, localizar o `onlineMeeting` pelo link, comprovar permissão de transcrição e política de acesso ao organizador, verificar que o artefato existe e registrar sua origem. O handler revalida a permissão da ação de IA antes de solicitar processamento; o worker revalida permissão e autorização imediatamente antes de enviar conteúdo à IA, inclusive se a intenção foi criada antes da revogação. Papéis que autorizam e destino de artefatos já derivados após revogação dependem de política aprovada pelo escritório: até sua aprovação, a geração automática fica desabilitada e a ata manual permanece disponível. O contrato de Graph é validado em tenant de teste antes de habilitar a geração automática em produção. [Graph calendário e Teams](https://learn.microsoft.com/graph/outlook-calendar-online-meetings) · [Transcrições](https://learn.microsoft.com/graph/api/onlinemeeting-list-transcripts?view=graph-rest-1.0).

## Confirmação da ata e geração do pré-contrato

O handler `Minutes/Confirm` confirma a versão da ata e, quando houver avanço para proposta, grava uma `ExternalOperation` de geração de pré-contrato na mesma transação. A unicidade por atendimento e versão confirmada evita intenções e minutas duplicadas em repetição ou concorrência. Sem avanço, o estado é `not_requested` e nenhuma intenção de geração é criada. Serviço/tipo ausentes, falta de permissão ou outra pré-condição bloqueada mantêm a ata confirmada e a geração `pending`, com motivo autorizado visível, sem envio indevido à IA.

O worker resolve a intenção para `PreContracts/Generate` sem chamada direta do handler de Minutes para o handler de outra fatia. Reaproveita o mecanismo persistido de T011, sem nova biblioteca de mensageria ou mediador. O caso de uso de pré-contrato revalida ator, recurso e permissão da ação imediatamente antes da IA e verifica modelo ativo, versão aprovada, compatibilidade e dados confirmados antes de gerar. Uma escolha ambígua permanece pendente; `PreContracts/Resume`, exposto por `PreContractEndpoints.cs`, registra a escolha/motivo autorizado ou retoma a operação após corrigir a pré-condição. Repetir uma operação concluída retorna a minuta existente. Cada nova versão confirmada da ata tem sua própria identidade de operação.

`preContractState` (`not_requested`, `pending`, `processing`, `generated`) descreve o processamento e não altera o estado de confirmação da ata nem confere aprovação jurídica à minuta. O detalhe do atendimento fornece esse estado e o motivo permitido. `minutes/confirm` responde 200 pela confirmação; a retomada responde 202 enquanto pendente e 200 quando já existe minuta. Falha de integração mantém pendência e evidência, com reautorização em nova tentativa.

## Publicação da lista documental

`Documents/GenerateChecklist` cria `CaseChecklist` em `draft`, vinculado ao atendimento e consultável somente por usuário interno autorizado; `AdjustChecklist` altera apenas rascunho com revisão esperada, autoria e motivo. `SendChecklist` publica a revisão como `sent`, registra `sentAt`/`sentBy` e uma intenção única de aviso na mesma transação. Consultas do parceiro expõem somente a revisão enviada e preservam o acesso autorizado aos PDFs iniciais. O estado de publicação é independente dos estados `pending/received` dos itens.

A revisão enviada é preservada. Repetir o mesmo envio, após reautorizar o recurso, reutiliza a publicação e a intenção de aviso; envio concorrente com revisão desatualizada ou chave reutilizada com dados diferentes resulta em 409. O handler de notificação recebe referência à revisão enviada; pending/accepted/failed/expired/unknown descrevem o aviso e delivered exige evidência específica do canal, conforme contracts/notifications.md. Uma falha não reverte a publicação nem faz o item parecer atendido.

## Núcleo reutilizável de administração

`Justina.AdminCore` define `User`, `PartnerScope` genérico, `PermissionGrant`, contratos `ModuleCatalog`, `AuthorizationPolicy`, `IdentityAdapter` e `AdministrationStore`, além de invariantes como concessão não exceder escopo do parceiro. Não conhece nomes de módulos do Justina, EF Core, Supabase, Teams ou aparência Bootstrap. O host registra o catálogo e políticas Justina, inclusive os identificadores das ações de IA, implementa armazenamento EF e integra autenticação. Os componentes administrativos sem regra de negócio vivem em `Justina.Ui.Shared` e recebem do hospedeiro contratos de interação e tokens/recursos visuais, sem chamar endpoints exclusivos do Justina. A PWA interna e uma aplicação de referência com catálogo, persistência e tema próprios renderizam os mesmos componentes. Teste de navegador na referência comprova aplicação dos tokens e componentes do outro host sem alterar o núcleo ou duplicar a interface.

## Dados, tenancy e autorização

PostgreSQL é a fonte de verdade. Atendimento tem `PartnerId NOT NULL` e `CreatedByUserId`; o parceiro é identificado desde o cadastro, nunca inferido depois de receber documentos. Para usuário de parceiro, o ID informado deve corresponder ao vínculo autorizado da sessão; usuário interno escolhe somente parceiro permitido. Ausência de vínculo é 400 e nenhum atendimento parcial é criado. Cada consulta, comando e download combina sessão atual, público, usuário ativo, ação, parceiro e recurso; 404 protege existência de recurso alheio e 403 nega ação conhecida. Não há identidade nem concessão de cliente final. Concessões são versionadas para revalidar resumos na próxima conexão.

O acesso da API ao Storage usa secret key de servidor e bucket privado por ambiente. Como essa chave ignora RLS, a API reautoriza cada recurso; não emitir URL assinada de documento sensível. Bucket e políticas são provisionados fora da PWA por scripts versionados/infra de implantação; política default deny. O fluxo de upload valida tipo PDF, tamanho configurado, autorização e vínculo; grava objeto com chave opaca e depois metadados. Falha parcial deixa item em reconciliação e limpeza de órfãos, sem declarar documento recebido. Download reautoriza antes de buscar bytes e retorna `no-store`. Migrações EF alteram só o schema do Justina, nunca tabelas `storage` geridas pelo Supabase; migração remota usa credencial e conexão direta separadas da API.

## PWA, UX e dados no dispositivo

Origens, manifestos e service workers separados isolam os dois públicos. Ambos seguem navegação sem dependência de cor: textos para etapa/estado/pendências, estados carregando/erro/sucesso, operação por teclado sem armadilhas, foco visível, controles e erros identificáveis por leitor de tela, alvo de toque adequado e comportamento responsivo Bootstrap. O dashboard prioriza fila, filtros, pendências e detalhes em desktop; a área parceira prioriza atendimentos, itens pendentes e ação de envio em uma coluna móvel. SC-013 verifica os fluxos essenciais de cada público em desktop e móvel compatíveis. Não renderizar conteúdo jurídico em notificação push.

O service worker publicado usa allowlist de shell estático com hash e uma tela offline genérica, com bypass explícito de API, auth e downloads, inclusive navegações que não podem cair no fallback `index.html`. `GET /api` não é cacheado. Cada publicação inspeciona o manifesto de assets gerado e registra o worker com `updateViaCache: 'none'`. Dados opcionais usam IndexedDB criptografado por usuário/origem/dispositivo, opt-in desativado inicialmente, segredo local não persistido, expiração absoluta de 24 h e exclusão em revogação local/logout/troca de conta. Após reconexão, `GetAuthorized` fornece versão de autorização e lista de aliases locais estáveis; o servidor resolve cada alias para o atendimento autorizado, e a PWA trava a exibição até limpar dados atingidos. Nenhum ID ou referência do atendimento no servidor é persistido offline. Um dispositivo sem rede não recebe revogação remota: expira localmente. Nenhuma mutação offline é enfileirada. Falha de storage ou segredo local perdido resulta em limpeza e nova sincronização online. Segredos de login e tokens nunca são mantidos nessa base. A API anuncia versão mínima de cliente para bloquear comandos de bundles antigos após atualização incompatível.

## Falhas, repetição e observabilidade

- Repetir agendamento reutiliza a operação e sua chave; `transactionId` deduplica somente a mesma criação no Graph. Reservas entre atendimentos distintos são coordenadas no PostgreSQL, mantidas durante incerteza e reconciliadas antes de liberar horário. Ver [agenda](contracts/scheduling.md).
- Processamento de ata exige autorização vigente para reunião, fonte e finalidade, concedida por papel habilitado em política aprovada, além da permissão da ação de IA; indisponibilidade ou revogação deixa pendência e permite ata manual. Resposta de IA nunca confirma dado.
- A proteção CSRF valida token explicitamente antes de qualquer handler de comando com cookie, inclusive JSON e `DELETE`; o endpoint de obtenção do token funciona antes do login e o token é renovado quando a sessão é criada. `SameSite` e a proteção automática de .NET 11 não substituem essa validação.
- Geração de pré-contrato mantém vínculo ao modelo e campos confirmados; tentativa duplicada não cria versões indistinguíveis.
- Upload usa checksum, chave opaca e estado transitório; resposta 201 apenas após objeto e vínculo persistidos. Erros não incluem nome/conteúdo do arquivo.
- Notificações guardam intenção única, tentativa, canal, expiração e falha sanitizada. Aceitação pelo gateway vira `accepted`; timeout pode ser `unknown`, sem promessa de exatamente uma entrega externa. Tag estável reduz avisos duplicados. Logs estruturados usam correlação, IDs opacos e códigos; nunca nomes, ata, PDF, token, endpoint push ou segredo.
- Migrações EF são job separado por ambiente; aplicação só inicia após schema compatível. Credenciais, bancos, buckets e seeds de teste isolados. Backups e restore de PostgreSQL e Storage precisam ser validados antes da produção.

## Contratos, testes e decisões

Ver [contracts/access.md](contracts/access.md), [contracts/initial-api.md](contracts/initial-api.md), [contracts/pwa.md](contracts/pwa.md), [contracts/scheduling.md](contracts/scheduling.md), [contracts/notifications.md](contracts/notifications.md) e [contracts/future-boundaries.md](contracts/future-boundaries.md). Cada rota/verbo recebe teste de integração com pipeline real; invariantes têm testes xUnit; EF roda sobre PostgreSQL; Storage é exercitado contra Supabase local separado da produção; browser testa as duas PWAs instaladas, offline, cache, consentimento, limpeza e SC-013. A integração do AdminCore e da mesma UI administrativa com host de referência comprova portabilidade e aderência visual. [quickstart.md](quickstart.md) especifica o fluxo previsto.

As alternativas e motivos constam de [research.md](research.md). Revisar esta arquitetura se o escritório rejeitar a janela offline de 24 h, se a captura de conteúdo do Teams exigir outro produto/licenciamento ou se métricas mostrarem inviabilidade do bundle WASM nos dispositivos alvo.

## Identidade do hospedeiro

`Justina.Api/Infrastructure/Identity` contém `AppIdentityUser`, stores EF/Npgsql e o adaptador de `IdentityAdapter`; não usar `auth.users` nem Supabase Auth. AdminCore guarda identidade administrativa opaca, público, estado e permissões e não herda `IdentityUser`. Senhas são definidas e verificadas por `UserManager`/`SignInManager`. Endpoints próprios evitam publicar o conjunto `MapIdentityApi` e seu registro público.

`AccountInvitation` representa ativação de conta previamente provisionada: token opaco criptograficamente aleatório, digest SHA-256 no registro de validação, propósito, revisão, validade, consumo e revogação. Um POST atômico define senha e ativa somente essa conta; reenvio invalida a emissão anterior e ativação não emite sessão. `AuthSession` registra sessão, público, validade absoluta e revogação; a validação de cada requisição confere sessão, security stamp e estado atual, sem aguardar intervalo de cache para aplicar bloqueio.

Cookie HttpOnly/Secure/host-only/SameSite=Lax, esquemas e nomes distintos por público, sem bearer na PWA. O proxy confiável determina a origem permitida e a audiência; cabeçalho arbitrário do browser não altera essa decisão. Data Protection tem key ring persistente e protegido por ambiente, compartilhado por réplicas compatíveis, com propósitos separados para cookies e envelopes de e-mail. O worker nunca inicia o host HTTP para reutilizar os casos de uso.

O job `bootstrap-admin`, executado explicitamente após migração, cria apenas o primeiro administrador e solicita ativação; se já existir, não concede outro acesso. SMTP via MailKit fica na infraestrutura; Mailpit somente dev/test. A outbox guarda somente referência a IdentityMessageDelivery, que mantém o envelope cifrado do convite para retry, nunca URL/token em claro. O envelope é eliminado após aceitação SMTP ou expiração; o registro de validação contém somente digest. Configuração e provas estão em [acesso](contracts/access.md) e [quickstart](quickstart.md).

## Coordenação de agenda

`OrganizerSchedule` é único por tenant e mailbox estável do organizador, não por parceiro. O handler de admissão bloqueia essa linha com `SELECT FOR UPDATE`, lê sobreposições `[start,end)` e grava reserva, operação e outbox na mesma transação curta. Todo caminho de escrita/liberação passa por essa coordenação, inclusive reconciliação; SQL específico fica na persistência da fatia e tem teste PostgreSQL. Não há extensão adicional, repositório genérico ou transação aberta durante chamada externa.

Worker reivindica operação por lease/geração persistida e reautoriza antes de Graph. Timeout mantém a reserva e o estado `reconciling`; lease vencido só permite recuperar processamento, nunca liberar o horário. Reagendamento conserva os intervalos atual e proposto até confirmação remota; `calendarView` paginado exclui somente o ID do próprio evento. Um escritor externo do Outlook não participa do lock: revalidar antes/depois e reconciliar, sem prometer atomicidade distribuída. [Contrato de agenda](contracts/scheduling.md).

## Notificações nas duas origens

`Notifications` possui preferências, inscrições e intenções; `Infrastructure/Messaging/WebPushAdapter` encapsula Lib.Net.Http.WebPush e seu HttpClient com política de saída. VAPID privado fica no servidor, separado por ambiente e área. O worker coordena tentativas duráveis; retry automático interno da biblioteca é desabilitado. O documento da PWA solicita permissão por gesto e coordena inscrição com PushManager/API; o service worker da origem recebe push e notificationclick. Não copiar chaves de inscrição para IndexedDB/localStorage/Cache API.

Cookie e material PushManager administrados pelo navegador não são o resumo opcional de FR-047. O código da PWA não persiste cópias desses segredos nem inclui conteúdo jurídico no payload. Endpoint push é entrada não confiável: HTTPS, host aprovado e IP público validado no transporte, sem redirects ou resolução DNS não verificada. Logout/troca de conta revogam vínculo e inscrição; um aviso já em trânsito permanece genérico. [Contrato de notificações](contracts/notifications.md).
