# Contrato HTTP — contratação e assinatura (evolução 2)

Este contrato define a evolução 2 de US7. Ele não adiciona rotas à entrega inicial. A resposta do cliente é obtida fora da Justina e registrada por pessoa autenticada e autorizada; o cliente final não recebe portal, sessão, link de acesso ou rota própria. A sequência e os critérios funcionais vêm de [spec.md](../spec.md#user-story-7--responder-a-proposta-e-assinar-prioridade-p2-evolucao-2), FR-035–FR-040, [modelo de dados](../data-model.md) e [limites das evoluções](future-boundaries.md).

## Regras de negócio aprovadas

Decisão do usuário registrada em 2026-10-25:

- Para todo tipo de contrato, são obrigatórios os dados de identificação e cadastro da contratante e da contratada, incluindo nome ou razão social, CPF ou CNPJ e os demais dados cadastrais aplicáveis; os serviços contratados; e os honorários.
- São signatários obrigatórios o responsável pela contratante, o responsável pela contratada e testemunhas. Todos os signatários registrados na versão devem assinar. Não há ordem obrigatória. O número de testemunhas é uma lista dinâmica; não se fixa uma quantidade além de exigir pelo menos uma.
- Enquanto houver assinaturas pendentes, a integração envia automaticamente um lembrete diário a cada signatário pendente. Para uma pessoa que já assinou, não são enviados novos lembretes. A rotina para quando todas as assinaturas obrigatórias forem confirmadas.

O contrato não inventa uma lista nominal de campos cadastrais além dos exemplos aprovados. Cada tipo de contrato pode apontar para campos adicionais configurados e confirmados pelo escritório; os valores precisam manter referência à informação cadastral conferida que os originou.

## Convenções, sessão e autorização

Base `/api/v1`, JSON UTF-8 `camelCase`, IDs opacos e timestamps ISO 8601 UTC. DTOs não expõem entidades de persistência. Respostas autenticadas usam `Cache-Control: no-store`; erros usam `ProblemDetails` sanitizado. Comandos de navegador exigem CSRF antes da validação de corpo ou qualquer mutação. Uma resposta `202` significa intenção persistida para processamento, não aceite do Clicksign, assinatura ou abertura de caso.

Apresentar uma proposta ou registrar uma resposta exige sessão ativa de equipe interna ou contato de parceiro, vínculo ao atendimento e concessão vigente para a ação e o recurso. Contato de parceiro fica limitado ao próprio parceiro. A versão apresentada deve ter aprovação jurídica vigente. A autoria e o instante são derivados da sessão validada e do servidor; nunca são aceitos como autoridade do corpo. Aprovar contrato exige sessão interna e permissão jurídica de aprovação. Alterar contrato, iniciar assinatura e consultar assinaturas exigem as respectivas permissões explícitas e o vínculo ao atendimento. A ausência de concessão nega a operação; não há herança implícita de uma permissão a outra.

O callback do Clicksign não usa cookie de usuário nem CSRF. Ele só pode alterar estado depois que o adaptador valida a autenticação/assinatura do provedor, resolve o evento para uma solicitação de assinatura persistida e confirma que o evento ainda pertence à versão vigente. O formato externo específico e a verificação criptográfica seguem a documentação do Clicksign no adaptador de T082; o contrato interno abaixo é normalizado e não confia em IDs ou estados enviados sem validação.

## DTOs essenciais

`PartySnapshot` contém o nome ou razão social, CPF/CNPJ e `registrationData` com os demais dados cadastrais obrigatórios da parte. `registrationData` preserva referência e versão do dado documental/cadastral conferido; o cliente não pode transformar dado não conferido em confirmado apenas enviando um indicador.

`ContractService` contém a descrição de cada serviço contratado. `ContractFee` contém a descrição do honorário, valor e moeda. `agreedConditions` preserva condições acordadas que vieram da proposta apresentada; a existência de uma condição não adiciona um campo obrigatório universal. Uma versão completa exige ao menos um serviço e um honorário, além das duas partes completas segundo os campos obrigatórios configurados para o tipo de contrato.

`ContractSigner` contém nome, endereço de contato usado pela assinatura externa e papel: `contracting_party_representative`, `contracted_party_representative` ou `witness`. A versão deve identificar um responsável de cada parte e ao menos uma testemunha. Cada signatário registrado é obrigatório; a ordem de assinatura é livre e não é representada como dependência entre signatários.

Em todas as respostas, `createdBy`, `approvedBy`, `presentedBy`, `recordedBy`, `requestedAt`, `approvedAt`, `presentedAt` e `recordedAt` são somente leitura e preenchidos no servidor. Alterações usam `expectedVersion`; uma versão aprovada é imutável. Uma alteração cria nova versão, mantém a proveniência e exige nova aprovação antes do envio ao Clicksign.

## Rotas

| Método e rota | Entrada → saída | Pré-condições e resultado |
| --- | --- | --- |
| `GET /attendances/{attendanceId}/contracting/proposal?opinionVersion={version}` | versão → projeção do parecer aprovado e condições apresentáveis | Equipe interna ou parceiro autorizado no atendimento. Somente a versão aprovada e vigente é retornada; rascunho, versão revogada ou atendimento fora do escopo retorna `404`. `401/403/404`; `no-store`. |
| `POST /attendances/{attendanceId}/contracting/presentations` | `{ opinionVersion }` → `201 { presentationId, opinionVersion, presentedBy, presentedAt }` | Registra a versão disponibilizada para apresentação externa, sem afirmar que a Justina contatou o cliente. Requer versão aprovada vigente e permissão de apresentação. O registro é imutável e vincula a versão apresentada ao ator e instante. `400` inválido; `401/403/404`; `409` aprovação ou versão mudou. |
| `POST /attendances/{attendanceId}/contracting/presentations/{presentationId}/responses` | `{ outcome, reason?, expectedVersion }` → `201` resposta registrada | `outcome` é `accepted`, `declined` ou `changes_requested`. `declined` exige motivo; `changes_requested` pode registrar o pedido de ajuste. Ator, instante, apresentação e parecer são ligados pelo servidor. Recusa encerra a oportunidade conforme FR-036; pedido de ajuste retorna a revisão jurídica e, se o escopo mudar, à análise documental/jurídica. `400/401/403/404/409`. |
| `GET /attendances/{attendanceId}/contracting` | sem corpo → resposta externa, versão final vigente, aprovação e estado das assinaturas visíveis ao ator | Reautoriza sessão, vínculo, ação e recurso em cada leitura. Respostas/contrato de outro atendimento não são expostos. `401/403/404`; `no-store`. |
| `PUT /attendances/{attendanceId}/contracting/final-contract` | `{ expectedVersion, contractingParty, contractedParty, services, fees, agreedConditions?, signers }` → nova versão e `missingFields` | Equipe interna com permissão de edição do contrato, atendimento com concordância registrada. Identificação das duas partes, serviços e honorários são obrigatórios em todo tipo; dados cadastrais adicionais seguem configuração aprovada do tipo. Signatários devem incluir representantes das duas partes e ao menos uma testemunha. `draft` pode retornar lacunas; só fica `complete` quando todas as entradas obrigatórias e origens estão conferidas. `400/401/403/404/409`. |
| `POST /attendances/{attendanceId}/contracting/final-contract/approval` | `{ expectedVersion }` → versão aprovada, aprovador e instante | Somente jurídico interno autorizado. Exige versão completa e vigente; aprovação sempre aponta para uma versão específica. `401/403/404`; `409` se faltarem campos, a versão tiver mudado ou o ator tentar aprovar versão que não pode revisar. |
| `POST /attendances/{attendanceId}/contracting/signature-requests` | `{ contractVersion }` + `Idempotency-Key` → `202 { operationId, status: pending }`, `Location` | Equipe interna autorizada; exige contrato completo com aprovação vigente e signatários obrigatórios. Persiste intenção idempotente antes do envio. Replay da mesma chave e conteúdo retorna a operação existente depois de reautorizar; chave repetida com conteúdo diferente retorna `409`. `400/401/403/404/409`; `503` somente antes da aceitação durável. |
| `GET /attendances/{attendanceId}/contracting/signature-requests/{operationId}` | ID da operação → aceite do provedor, versão e estado de cada signatário | Reautoriza sessão, vínculo, ação e recurso em cada consulta. O aceite do Clicksign não equivale a assinatura. `401/403/404`; `no-store`. |
| `POST /integrations/clicksign/signature-events` | evento externo autenticado → `202` ou confirmação idempotente | Entrada exclusiva do adaptador do provedor, sem sessão de usuário/CSRF. Valida assinatura do webhook, identidade da solicitação, versão e ID único do evento antes de gravar. Evento já recebido é reconhecido sem duplicar transição. Evento inválido ou não associado não altera estado. |

Não existe rota pública para resposta do cliente final, assinatura direta na Justina ou concessão temporária. O cliente responde fora do sistema; o usuário autorizado registra essa resposta.

## Ciclo de assinatura e eventos

O endpoint persiste uma intenção de envio antes do efeito externo. O worker reautoriza o ator, contrato, permissão, atendimento, versão aprovada e signatários imediatamente antes do envio. A confirmação de aceite do Clicksign registra que a solicitação foi aceita pelo provedor, não que qualquer assinatura foi concluída.

O adaptador converte callbacks validados em eventos internos com ID externo, solicitação, versão, signatário, tipo e instante do provedor. Eventos repetidos são idempotentes. Uma assinatura só é marcada como concluída após evento válido para aquele signatário e solicitação. Eventos de assinatura de versões obsoletas são preservados para auditoria, mas não satisfazem os signatários da versão vigente.

Enquanto existir signatário pendente, cada janela diária configurada cria uma intenção de lembrete para cada pendente, no máximo uma vez por solicitação, signatário e janela. A chave de unicidade evita lembrete duplicado em retomada/reinício do worker; horário e fuso da janela são configuração operacional, pois o negócio definiu a frequência diária, não a hora de envio. Cada lembrete é enviado somente a quem ainda não assinou; aceite do Clicksign é registrado como aceite pelo provedor, não como entrega ou assinatura. Uma falha fica rastreável na intenção daquele dia, sem criar lembrete duplicado. Ao confirmar assinatura de uma pessoa, ela deixa de receber lembretes. Depois que todos os signatários obrigatórios da versão forem confirmados, o worker não agenda novos lembretes e a versão passa ao estado `signed`. A abertura do caso e o arquivamento são responsabilidade da fatia posterior T083.

Eventos internos mínimos:

- `ContractSignatureRequestQueued`: intenção durável criada para uma versão aprovada.
- `ContractSignatureRequestAccepted`: Clicksign aceitou a solicitação; assinaturas continuam pendentes.
- `ContractSignerSigned`: assinatura de signatário confirmado por callback validado.
- `ContractSignerReminderQueued`: lembrete diário persistido para signatário ainda pendente.
- `ContractSignerReminderAccepted`: provedor aceitou o lembrete; isso não comprova recebimento.
- `ContractFullySigned`: todos os signatários obrigatórios da versão vigente foram confirmados.

O conteúdo do contrato, dados pessoais, endereços de contato, tokens e payloads integrais de webhook não aparecem em logs. Eventos duráveis mantêm somente IDs, versões, papel/estado, instante e referências necessárias à auditoria.

## Invariantes e erros

1. Uma apresentação sempre identifica uma versão de parecer aprovada; qualquer mudança ou revogação invalida novas apresentações daquela versão.
2. A resposta externa sempre referencia `presentationId` e versão; a Justina registra autor e instante e nunca autentica o cliente final.
3. A versão final conserva proveniência dos dados cadastrais conferidos. Edição cria versão; aprovação anterior não migra para a nova.
4. Clicksign só recebe contrato completo e aprovado, com dois representantes e todas as testemunhas registradas como signatárias obrigatórias.
5. Cada signatário e evento são rastreados separadamente. Só assinatura confirmada de todos permite `signed`; o caso não é aberto por aceite de envio, decurso de tempo ou lembrete.
6. Enquanto existir assinatura pendente, cada signatário pendente recebe no máximo um lembrete por dia. Falha ou timeout mantém estado/pendência consultável e não fabrica aceite ou assinatura.
7. Reautorizar antes de efeitos externos e leituras; persistir intenção/outbox antes do Clicksign; nunca manter transação PostgreSQL aberta durante chamada externa.

Usar `400 ValidationProblemDetails` para entrada incompleta/malformada, `401` para sessão inválida, `403` para ação sem permissão, `404` para recurso inexistente ou fora do escopo, `409` para revisão/estado/versão divergente e `500 ProblemDetails` sanitizado. `503` é permitido somente antes de aceitar duravelmente uma intenção. Webhook inválido não pode modificar versão, signatário ou estado do caso.

## Validação prevista

Testar cada combinação de rota/verbo no pipeline real e CSRF nos comandos de navegador. Cobrir campos obrigatórios comuns em todos os tipos, dados cadastrais adicionais configurados, lacunas, origem conferida, serviços/honorários, partes e signatários; garantir aprovação somente por versão completa, invalidação após edição, apresentação apenas de parecer aprovado, recusa com motivo, pedido de ajuste e retorno de escopo. Para Clicksign, cobrir chave idempotente, timeout/retomada, callback inválido, repetido e fora de versão, assinaturas parciais, um signatário que deixa de receber lembretes após assinar, no máximo um lembrete diário por pendente, término dos lembretes quando todos assinam e bloqueio de abertura de caso até `ContractFullySigned`. Confirmar que nenhum cenário cria login, rota ou concessão ao cliente final.

Rastreio: US7, FR-035–FR-040, SC-008; [API de revisão jurídica](legal-review-api.md), [limites das evoluções](future-boundaries.md), [API inicial](initial-api.md), [acesso](access.md), [arquitetura](../architecture.md) e [modelo de dados](../data-model.md).
