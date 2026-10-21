# Modelo de dados conceitual — feature 001

Este modelo deriva da [spec](spec.md). Campos técnicos são propostas de persistência, não novas regras de negócio. Nomes de código em inglês; rótulos da UI seguem o português da spec. IDs opacos, `createdAt`, `updatedAt` e versão de concorrência acompanham agregados mutáveis. Tabelas de histórico são append-only quando a spec exige versões anteriores. Migrar por ambiente via job explícito.

## Entrega inicial

| Entidade/agregado | Campos centrais | Relações e restrições |
| --- | --- | --- |
| `User` / `Partner` | IDs opacos, público internal/partner, e-mail normalizado, estado invited/active/blocked e vínculo do usuário de parceiro | Apenas equipe interna e parceiros comerciais são usuários; cliente final é dado do atendimento. AdminCore define regras genéricas; host vincula identidade e persiste |
| `ModuleDefinition`, `PermissionGrant`, `AccessRevision` | chave de módulo/ação, sujeito, escopo, versão de autorização, ator/data | Catálogo e política específicos do Justina vêm do host; alterações incrementam revisão para invalidar resumo local |
| `ContractTemplate` / `TemplateVersion`; `OpinionTemplate` / `OpinionTemplateVersion` | modelo com metadados administrativos, estado ativo/desativado e revisão; versão com serviço, tipo, conteúdo/referência privada, aprovação, autor/data | Ambos existem na inicial; mudança de conteúdo/aplicabilidade aprovada cria nova versão imutável. Desativação impede novas seleções e preserva vínculos anteriores. Modelo de parecer só produz parecer na evolução 1 |
| `DocumentChecklistTemplate` / `ChecklistTemplateVersion` | serviço, versão, estado de aprovação, itens definidos | Lista enviada deve derivar de versão aprovada. Sem lista aplicável, pendência sem envio |
| `Lead` / `Attendance` | nome/contato/e-mail/motivo do cliente final, origem, `partnerId` obrigatório, `createdByUserId`, comercial, etapa, estado, pendências e revisão | FK de parceiro NOT NULL desde criação; usuário interno pode registrar em nome dele, preservando a própria autoria; usuário de parceiro não escolhe vínculo fora do escopo. Cadastro sem parceiro é recusado antes de persistir |
| `AssignmentPolicy` / `AssignmentEvent` | modo manual/rodízio, elegibilidade de comerciais ativos, cursor técnico, ator/data | Política default manual; sem elegível mantém pendência. Mudança de modo não redistribui atendimento anterior |
| `AppIdentityUser`, `AccountInvitation`, `AuthSession` | identidade do host, hash de senha Identity; convite com digest, propósito, emissão/validade/consumo/revogação; sessão com público, validade absoluta e revogação | Nenhum tipo Identity entra no AdminCore; convite só ativa conta pré-criada e não autentica nem concede acesso ao cliente final; sessão é verificada a cada requisição |
| `Meeting` / `MeetingRevision` / `Participant` | horário, timezone, organizador, `event.id`, `event.transactionId`, `onlineMeeting.joinUrl`, ocorrência confirmada, participantes e revisões | Horário solicitado separado do confirmado e referência à operação/reserva; confirmação só após evento externo e link verificados; ID/transação permitem reconciliar retries; reagendamento mantém histórico. Data atingida não implica realização |
| `MeetingContent` / `ContentUseAuthorization` | reunião, referência privada, tipo e ID do artefato Graph quando houver, origem; autorização com ator/papel verificado, evidência, fonte, finalidade, instante, estado e evento de revogação | Link Teams não equivale a transcrição; sem artefato e autorização vigente no escopo aprovado, bloqueia IA; revogação impede novos processamentos e ata manual continua possível. Papel autorizador e destino de artefatos derivados dependem de política do escritório |
| `Minute` / `MinuteVersion` / `MinuteField` | reunião, versão, relato, serviço, escopo, entregas, valores, pagamento, partes, estado por campo, fonte, autor | Campo proposto/pendente/corrigido/confirmado; versão anterior preservada. Só dado confirmado alimenta pré-contrato; confirmação com avanço persiste intenção de geração na mesma transação, sem desfazer a ata se a geração ficar pendente |
| `PreContract` / `PreContractVersion` | atendimento, versão confirmada da ata, referência à operação de geração, versão de modelo, campos confirmados usados, lacunas, estado | No máximo uma operação e uma minuta gerada por atendimento/versão confirmada da ata; retomada conserva identidade. Inicial termina em `generated`; estado de processamento é separado da confirmação da ata |
| `CaseChecklist` / `ChecklistItem` / `ChecklistAdjustment` | atendimento, versão de lista, `publicationState`, revisão enviada, `sentAt`/`sentBy`, itens, motivo/autor/data do ajuste e referência à intenção de aviso | `draft` é interno e ajustável; envio publica revisão `sent` e intenção única de aviso atomicamente. Parceiro consulta somente revisão enviada; `pending/received` dos itens não significa suficiência |
| `Document` / `DocumentRevision` | atendimento, item opcional, remetente, data, bucket/chave opaca, MIME, tamanho, checksum, estado de upload/classificação | PDF anterior à lista permanece sem item até classificação; objeto privado, metadados no PostgreSQL |
| `Notification` / `DeliveryAttempt` / `AttendanceEvent` | evento, destinatário, inscrição/canal, status, tentativa, próximo envio, expiração, autoria e revisão | Intenção única por evento/destinatário/inscrição/canal; accepted não comprova entrega. Timeout pode ser unknown; falha não apaga pendência nem reverte evento de negócio |
| `ExternalOperation` | tipo de ação, referência ao recurso, ator solicitante, chave idempotente, estado/tentativa e momento | Confirmação da ata e envio de lista persistem suas intenções atomicamente; chave de negócio única por atendimento/versão da ata ou lista/revisão enviada. Trabalho pendente não incorpora conteúdo jurídico no payload; antes de enviar dados à IA, o worker revalida permissão da ação e autorização vigente da fonte, inclusive após revogação |

**Validação**: lead exige parceiro comercial autorizado e nome, contato, e-mail e motivo válidos (FR-009); o contrato HTTP deve apontar erros por campo. Documento aceito para a lista é PDF (FR-025), com tamanho máximo operacional configurável e validação de MIME/assinatura de arquivo. Horários são armazenados em UTC com timezone original para exibição e convite. E-mail de conta é normalizado e único no Identity do host; e-mail do cliente final é dado de contato, sem concessão de acesso. Não confundir contatos de clientes com contas de usuário. O tipo/serviço para modelo e lista deve corresponder aos catálogos aprovados; o produto não cria cláusulas ou documentos automaticamente sem modelo/lista. `rowVersion`/token de concorrência evita sobrescrever revisões.

## Estados e transições principais

| Agregado | Transições aceitas na entrega inicial | Bloqueios |
| --- | --- | --- |
| Atendimento | `new` → `awaiting_assignment` ou `assigned` → `awaiting_schedule` → `scheduled` → `meeting_pending_confirmation` → `meeting_held` → `minutes_pending_review` → `minutes_confirmed` → `documents_pending/received` | Etapa só avança por resposta/evento confirmado; falta de integração deixa pendência. Nomes são técnicos e poderão ser refinados sem alterar o comportamento da spec |
| Reunião | `proposed` → `confirmation_pending` → `confirmed` → `held`; reagendamento pendente conserva horário confirmado anterior | 202 é operação aceita. Só evento e link verificados confirmam; data passada não marca held; conflito ou falha não confirma |
| Campo de ata | `proposed`/`pending` → `corrected`/`confirmed` com autor e fonte | IA não converte automaticamente em `confirmed` |
| Geração de pré-contrato | `not_requested` sem avanço; com intenção: `pending` → `processing` → `generated`, com retorno a `pending` em bloqueio/falha | Confirmação da ata é preservada; retomada conserva a operação e não duplica minuta; IA e modelo são revalidados |
| Pré-contrato | `generated` | Sem estado `reviewed`, `approved`, `complete` ou `signed` na inicial |
| Lista documental | `draft` → `sent` após envio explícito | Parceiro não consulta rascunho; ajuste só antes do envio; revisão enviada e intenção de aviso únicas, sem reverter publicação por falha do aviso |
| Item documental | `pending` → `received` após PDF vinculado; classificação pode ocorrer posteriormente | `received` não vira `sufficient` na inicial |
| Aviso | `pending` → `accepted` ou `failed/expired/unknown`; `delivered` somente com evidência específica do canal | 201 Web Push não comprova dispositivo; retransmissão pode ocorrer após resultado incerto; intenção e tag permanecem estáveis |

Esses estados técnicos representam fatos/pendências da spec; não autorizam outras transições jurídicas. Histórico de negócio registra quem, quando, valor anterior/novo e versão afetada, sem copiar conteúdo sensível para logs.

## Dados PWA no cliente

`OfflineConsent` é preferência por usuário/origem/dispositivo, desativada inicialmente. `OfflineSummaryEnvelope` contém alias local não nominativo, etapa, estado resumido, contagem de pendências, instante de sincronização, expiração e revisão de autorização; o servidor mantém a associação do alias estável ao atendimento daquele usuário para revalidar a lista após reconexão. Nenhum ID ou referência do atendimento no servidor é persistido no dispositivo. Envelope persistido é ciphertext AES-GCM, salt/nonce/parâmetros de derivação e versão de formato. Segredo local/chave não persistem. Nenhum nome, contato, motivo, texto de pendência, reunião, ata, documento, modelo, minuta, parecer, contrato, token ou credencial integra esse modelo. Ao expirar em 24 h, fazer logout, trocar conta ou revogar opção, limpar o conteúdo. A preferência de manter dados não altera o prazo de guarda dos registros no servidor (FR-043).

## Evoluções reservadas, sem migração antecipada obrigatória

| Evolução | Agregados previstos | Regra de ativação |
| --- | --- | --- |
| 1 | `DocumentReview`, `ExtractedFact`, `OpinionVersion`, `LegalApproval` | Jurídico confere/libera documento antes de extração; parecer só apresentável após aprovação da versão; seu modelo versionado já é administrado na inicial |
| 2 | `ProposalPresentation`, `ClientResponse`, `FinalContractVersion`, `ContractApproval`, `Signer`, `SignatureEvent`, `LegalCase` | Resposta vinculada ao parecer; Clicksign só após contrato completo/aprovado; caso só após todas assinaturas |
| 3 | `ExecutionTask`, `DepartmentNotice`, `OperationalMetricSnapshot` | Criados após caso aberto; prestação jurídica humana preservada |

Não criar colunas/fluxos operacionais de parecer, Clicksign ou execução na migração inicial apenas por constarem neste mapa. Implementar cada evolução com seus contratos e testes próprios.

## Novos dados de infraestrutura e coordenação

| Entidade | Campos e restrições |
| --- | --- |
| `OrganizerSchedule` | Chave única tenant + mailbox estável do organizador; linha de coordenação bloqueada antes de toda alteração de reserva; não inclui parceiro na chave, pois a agenda pode receber atendimentos de parceiros distintos |
| `MeetingReservation` | organizer, meetingId, operationId, início/fim UTC `[start,end)`, papel current/proposed, estado active/released e revisão; start < end; sobreposições de reuniões distintas impedidas pelo protocolo transacional; reserva não expira por lease do worker |
| `SchedulingOperation` | attendanceId/meetingId, tipo, ator, ação, payload/hash, idempotencyKey, Graph transactionId/marcador, estado, lease/geração, tentativas e diagnóstico permitido; uma mutação ativa por reunião |
| `PushSubscription` | usuário, público/origem aprovada, hash único de endpoint, endpoint/auth cifrados, p256dh, vapidKeyId, sessão de associação, expiração nullable, estado e datas; endpoint não tem associação ativa com duas contas |
| `BootstrapState` | Marca única de inicialização do primeiro administrador, ator técnico e instante; lock/consumo atômico impedem dois jobs de concederem acesso inicial |
| `IdentityMessageDelivery` | convite/conta, destinatário e envelope cifrado Data Protection, tentativas e expiração; token em claro não integra logs nem outbox genérica; remover envelope após aceitação SMTP/expiração |

Operação de agenda: `pending → processing → succeeded|conflict|failed`; resposta externa incerta vira `reconciling` e mantém reserva. Somente prova de ausência/falha definitiva ou confirmação reconciliada libera o intervalo apropriado. Reagendamento conserva current e proposed enquanto o resultado for incerto. [Contrato](contracts/scheduling.md).

Convite: `issued → consumed|revoked|expired`; reenvio revoga a emissão anterior. Conta invited não faz login; ativação concorrente consome uma única vez. Sessão: `active → revoked|expired`; público, stamp e estado são conferidos a cada requisição. Recuperação de senha Identity invalida sessões após sucesso. [Contrato](contracts/access.md).

Endpoint e auth de push são protegidos como capacidades de envio no servidor. Material nativo PushManager/cookie é administrado pelo navegador e não é copiado para o envelope de resumos, IndexedDB, localStorage ou Cache API. [Notificações](contracts/notifications.md).
