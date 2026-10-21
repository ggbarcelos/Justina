# Modelo de dados conceitual — feature 001

Este modelo deriva da [spec](spec.md). Campos técnicos são propostas de persistência, não novas regras de negócio. Nomes de código em inglês; rótulos da UI seguem o português da spec. IDs opacos, `createdAt`, `updatedAt` e versão de concorrência acompanham agregados mutáveis. Tabelas de histórico são append-only quando a spec exige versões anteriores. Migrar por ambiente via job explícito.

## Entrega inicial

| Entidade/agregado | Campos centrais | Relações e restrições |
| --- | --- | --- |
| `User` / `Partner` | IDs, identificação, e-mail normalizado, estado ativo/bloqueado; parceiro com estado e escopo | Usuário parceiro pertence a parceiro; concessão individual não excede escopo. `AdminCore` define invariantes genéricas, host persiste |
| `ModuleDefinition`, `PermissionGrant`, `AccessRevision` | chave de módulo/ação, sujeito, escopo, versão de autorização, ator/data | Catálogo e política específicos do Justina vêm do host; alterações incrementam revisão para invalidar resumo local |
| `ContractTemplate` / `TemplateVersion` | serviço, tipo, versão, estado aprovado/desativado, referência privada ao artefato, autor/data | Versão aprovada é imutável; pré-contrato aponta versão exata. Modelo de parecer pode ser cadastrado inicialmente, mas uso no parecer só na evolução 1 |
| `DocumentChecklistTemplate` / `ChecklistTemplateVersion` | serviço, versão, estado de aprovação, itens definidos | Lista enviada deve derivar de versão aprovada. Sem lista aplicável, pendência sem envio |
| `Lead` / `Attendance` | nome/contato/e-mail/motivo do lead, origem, parceiro opcional, comercial, etapa, estado, pendências e versão | Um lead válido origina atendimento identificável. Etapa da jornada não equivale à fase de entrega. Autorização por vínculo e recurso |
| `AssignmentPolicy` / `AssignmentEvent` | modo manual/rodízio, elegibilidade de comerciais ativos, cursor técnico, ator/data | Política default manual; sem elegível mantém pendência. Mudança de modo não redistribui atendimento anterior |
| `ClientAccessGrant` | atendimento, etapa, e-mail validado, hash do token, validade, uso/revogação | Token em claro não é persistido; não dá acesso a outro atendimento. Nova etapa exige novo acesso temporário conforme spec |
| `Meeting` / `MeetingRevision` / `Participant` | horário, timezone, organizador, `event.id`, `event.transactionId`, `onlineMeeting.joinUrl`, ocorrência confirmada, participantes e revisões | Confirmação só após evento externo confirmado; ID/transação permitem reconciliar retries; reagendamento mantém histórico. Data atingida não implica realização |
| `MeetingContent` / `ContentUseAuthorization` | reunião, referência privada, tipo e ID do artefato Graph quando houver, origem; autorização com ator/papel verificado, evidência, fonte, finalidade, instante, estado e evento de revogação | Link Teams não equivale a transcrição; sem artefato e autorização vigente no escopo aprovado, bloqueia IA; revogação impede novos processamentos e ata manual continua possível. Papel autorizador e destino de artefatos derivados dependem de política do escritório |
| `Minute` / `MinuteVersion` / `MinuteField` | reunião, versão, relato, serviço, escopo, entregas, valores, pagamento, partes, estado por campo, fonte, autor | Campo proposto/pendente/corrigido/confirmado; versão anterior preservada. Só dado confirmado alimenta pré-contrato |
| `PreContract` / `PreContractVersion` | atendimento, versão de modelo, campos confirmados usados, lacunas, estado | Inicial termina em `generated`; aprovação jurídica e assinatura não existem nesta fase |
| `CaseChecklist` / `ChecklistItem` / `ChecklistAdjustment` | atendimento, versão de lista, itens, motivo/autor/data do ajuste | Ajuste antes do envio por autorizado; estados `pending`/`received` não significam suficiência |
| `Document` / `DocumentRevision` | atendimento, item opcional, remetente, data, bucket/chave opaca, MIME, tamanho, checksum, estado de upload/classificação | PDF anterior à lista permanece sem item até classificação; objeto privado, metadados no PostgreSQL |
| `Notification` / `DeliveryAttempt` / `AttendanceEvent` | evento, destinatário, canal, status/tentativa, momento, ação, autor, revisão | Aviso sem conteúdo sensível. Falha de canal não apaga pendência nem reverte evento de negócio |
| `ExternalOperation` | tipo de ação, referência ao recurso, ator solicitante, chave idempotente, estado/tentativa e momento | Trabalho pendente não incorpora conteúdo jurídico no payload; antes de enviar dados à IA, o worker revalida permissão da ação e autorização vigente da fonte, inclusive após revogação |

**Validação**: lead exige nome, contato, e-mail e motivo válidos (FR-009); o contrato HTTP deve apontar erros por campo. Documento aceito para a lista é PDF (FR-025), com tamanho máximo operacional configurável e validação de MIME/assinatura de arquivo. Horários são armazenados em UTC com timezone original para exibição e convite. E-mail é normalizado para busca, sem substituir a grafia fornecida. O tipo/serviço para modelo e lista deve corresponder aos catálogos aprovados; o produto não cria cláusulas ou documentos automaticamente sem modelo/lista. `rowVersion`/token de concorrência evita sobrescrever revisões.

## Estados e transições principais

| Agregado | Transições aceitas na entrega inicial | Bloqueios |
| --- | --- | --- |
| Atendimento | `new` → `awaiting_assignment` ou `assigned` → `awaiting_schedule` → `scheduled` → `meeting_pending_confirmation` → `meeting_held` → `minutes_pending_review` → `minutes_confirmed` → `documents_pending/received` | Etapa só avança por resposta/evento confirmado; falta de integração deixa pendência. Nomes são técnicos e poderão ser refinados sem alterar o comportamento da spec |
| Reunião | `proposed` → `confirmed` → `held` quando comercial registra ocorrência; reagendamento cria revisão de `confirmed` | Falha Graph ou horário ocupado não confirma; data passada não marca `held` |
| Campo de ata | `proposed`/`pending` → `corrected`/`confirmed` com autor e fonte | IA não converte automaticamente em `confirmed` |
| Pré-contrato | `generated` | Sem estado `reviewed`, `approved`, `complete` ou `signed` na inicial |
| Item documental | `pending` → `received` após PDF vinculado; classificação pode ocorrer posteriormente | `received` não vira `sufficient` na inicial |
| Aviso | `pending` → `delivered` ou `failed`, com novas tentativas rastreadas | Falha não altera estado do atendimento |

Esses estados técnicos representam fatos/pendências da spec; não autorizam outras transições jurídicas. Histórico de negócio registra quem, quando, valor anterior/novo e versão afetada, sem copiar conteúdo sensível para logs.

## Dados PWA no cliente

`OfflineConsent` é preferência por usuário/origem/dispositivo, desativada inicialmente. `OfflineSummaryEnvelope` contém alias local não nominativo, etapa, estado resumido, contagem de pendências, instante de sincronização, expiração e revisão de autorização; o servidor mantém a associação do alias estável ao atendimento daquele usuário para revalidar a lista após reconexão. Nenhum ID ou referência do atendimento no servidor é persistido no dispositivo. Envelope persistido é ciphertext AES-GCM, salt/nonce/parâmetros de derivação e versão de formato. Segredo local/chave não persistem. Nenhum nome, contato, motivo, texto de pendência, reunião, ata, documento, modelo, minuta, parecer, contrato, token ou credencial integra esse modelo. Ao expirar em 24 h, fazer logout, trocar conta ou revogar opção, limpar o conteúdo. A preferência de manter dados não altera o prazo de guarda dos registros no servidor (FR-043).

## Evoluções reservadas, sem migração antecipada obrigatória

| Evolução | Agregados previstos | Regra de ativação |
| --- | --- | --- |
| 1 | `DocumentReview`, `ExtractedFact`, `OpinionTemplateVersion`, `OpinionVersion`, `LegalApproval` | Jurídico confere/libera documento antes de extração; parecer só apresentável após aprovação de versão |
| 2 | `ProposalPresentation`, `ClientResponse`, `FinalContractVersion`, `ContractApproval`, `Signer`, `SignatureEvent`, `LegalCase` | Resposta vinculada ao parecer; Clicksign só após contrato completo/aprovado; caso só após todas assinaturas |
| 3 | `ExecutionTask`, `DepartmentNotice`, `OperationalMetricSnapshot` | Criados após caso aberto; prestação jurídica humana preservada |

Não criar colunas/fluxos operacionais de parecer, Clicksign ou execução na migração inicial apenas por constarem neste mapa. Implementar cada evolução com seus contratos e testes próprios.
