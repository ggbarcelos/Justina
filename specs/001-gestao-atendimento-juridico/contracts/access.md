# Contratos de acesso — entrega inicial

Base `/api/v1`; JSON UTF-8 camelCase, timestamps UTC ISO 8601, IDs opacos e respostas `no-store`. Somente equipe interna e contatos de parceiros previamente cadastrados acessam a Justina. O cliente final não tem conta, cadastro público, portal ou acesso temporário. O contato de um parceiro é uma identidade individual vinculada ao parceiro; a conta do parceiro não é compartilhada entre seus colaboradores.

Todas as rotas de administração exigem sessão interna ativa e validada e associação persistida ao papel Identity `administrator`, conferida novamente no banco em cada requisição. Uma sessão interna comum não concede acesso administrativo.

## Cadastro do parceiro, contatos e concessões

O parceiro é cadastrado como pessoa física (nome completo, CPF e endereço) ou pessoa jurídica (razão social, CNPJ e endereço). Os dados de identificação pertencem ao parceiro; nome e e-mail de login pertencem a cada contato. Uma pessoa física pode ser adicionada como seu próprio contato. E-mail normalizado identifica uma única conta.

| Método e rota | Entrada → saída | Autorização e regras |
| --- | --- | --- |
| `GET /partners` | filtro/paginação → parceiros e estado | Administrador interno; inclui metadados, não expõe credenciais |
| `POST /partners` | tipo, identificação e endereço → `201` parceiro | Administrador interno; CPF para PF, CNPJ para PJ; validação por campo, e-mail de contato não pertence ao cadastro jurídico do parceiro |
| `PATCH /partners/{partnerId}` | identificação, endereço, estado/escopo máximo e revisão esperada → parceiro/revisão | Administrador interno; redução de escopo incrementa revisão e passa a valer na próxima chamada; `400/403/404/409` |
| `GET /partners/{partnerId}/contacts` | filtro/paginação → contatos e resumo de acesso | Administrador interno; somente contatos daquele parceiro |
| `POST /partners/{partnerId}/contacts` | nome, e-mail, nível de acesso, ajustes individuais e menus visíveis → `201` contato com resumo efetivo | Administrador interno; um fluxo salva identidade e acesso; contato sem nível/permissões permanece pendente e não pode autenticar |
| `POST /partners/{partnerId}/contacts/preview` | nome, e-mail, `expectedPartnerRevision` e configuração de acesso → resumo efetivo proposto | Administrador interno; consulta catálogo, versão selecionada e teto atuais; retorna revisão do parceiro e `canActivate`; não grava contato, concessão ou revisão; revisão obsoleta retorna `409` |
| `PATCH /partners/{partnerId}/contacts/{contactId}` | dados, estado, nível, ajustes, menus e revisão esperada → contato/resumo/revisão | Administrador interno; contato deve pertencer ao parceiro; escopo não ultrapassa o teto dele; `400/403/404/409` |
| `GET /access/catalog` | sem corpo → níveis reutilizáveis, módulos, recursos, ações e IDs de menu | Administrador interno; inclui apenas itens disponíveis no host e no escopo máximo selecionado |
| `GET /users` | `page` e `pageSize` → `{ items, totalCount, page, pageSize }`; itens têm `id`, `name`, `email`, `state`, `revision`, `profiles` e `isAdministrator` | Somente administrador interno com sessão ativa; consulta paginada de contas internas, sem contatos parceiros ou credenciais; página e perfis usam snapshot relacional consistente, resposta `no-store`; `400/401/403` |
| `POST /users` | nome, e-mail e dados de usuário interno → `201` usuário `invited` | Administrador interno; esta rota não cria contato de parceiro e não aceita cadastro público |
| `POST /users/{userId}/activation` | `expectedRevision` → `202` nova ativação e revisão atualizada | Administrador interno; somente usuário `invited`; revoga convites não consumidos e mensagens pendentes anteriores, enfileira nova mensagem protegida e avança a revisão do usuário na mesma transação; `400/403/404/409` |
| `PATCH /users/{userId}` | `expectedRevision` e campos suportados `name`/`state` → usuário/revisão | Administrador interno; estado aceito é `active` ou `blocked`; somente conta já ativada pode alternar entre eles; `pending`/`invited` só sai desse ciclo pela ativação com link consumido. Repetir o mesmo estado incrementa a revisão sem invalidar sessões; transição real gira o security stamp e revoga todas as sessões na mesma transação. Login exige estado persistido `active`; após desbloquear, exige novo login. Revisão obsoleta retorna `409`; `400/403/404/409` |
| `PUT /users/{userId}/profiles` | `expectedRevision` e lista completa `profiles` (`lawyer`, `commercial` ou `[]`) → perfis/revisão | Administrador interno; somente perfis explicitamente enumerados podem ser alterados; `administrator` não pode ser concedido/removido por esta rota. Mudança efetiva incrementa a revisão, gira o security stamp e revoga sessões e inscrições push ativas na mesma transação; revisão obsoleta retorna `409`; `400/403/404/409` |

O PATCH de usuário interno altera apenas nome e estado; não atribui nem remove papéis Identity. A revisão avança também quando o PATCH repete o estado atual, sem girar o security stamp ou revogar sessões nesse caso. Uma transição efetiva entre `active` e `blocked` revoga as sessões e gira o stamp em ambos os sentidos; tickets anteriores não voltam a valer depois do desbloqueio. A rota de perfis modifica apenas `lawyer` e `commercial`, exige revisão atual e invalida sessões anteriores após uma mudança efetiva. O login verifica o estado persistido dentro da transação serializada com bloqueio/desbloqueio, e somente cria sessão para identidade `active`.

Os níveis reutilizáveis são predefinidos pelo escritório como ponto de partida (por exemplo, “operacional” ou “consulta”). Selecionar um nível carrega um conjunto de permissões; na mesma tela, o administrador pode ajustar recursos e ações individualmente e escolher os menus visíveis. `POST /partners/{partnerId}/contacts/preview` calcula a proposta no servidor para um nome/e-mail ainda não persistidos, sem gravações; só fica ativável quando parceiro e concessão permitem. O contato recebe um snapshot versionado do nível e das permissões efetivas, evitando que a edição futura de um nível altere acessos já atribuídos sem revisão explícita. Um nível não pode conceder algo fora do escopo máximo do parceiro.

Permissões de contato são calculadas dentro do limite do parceiro e revalidadas no servidor. A visibilidade do menu controla apenas a navegação; não concede ação ou acesso a dados. A API verifica ação, recurso e vínculo do parceiro inclusive em links diretos. Redução do teto, alteração da concessão ou bloqueio incrementa a revisão aplicável e invalida decisões/sessões conforme os parâmetros abaixo. O servidor deriva o ator da sessão autenticada de administrador interno; o cliente não envia o ID do ator no corpo. Cada revisão de concessão registra ator e instante. Bloquear ou desbloquear contato registra, na mesma gravação da revisão do contato, estado anterior/novo, ator e instante; o histórico de transições é append-only.

## Acesso a leads e documentos

| Perfil | Ações definidas | Escopo |
| --- | --- | --- |
| Administrador interno | Cadastrar/consultar leads; enviar e ler PDFs/documentos | Escopo interno do escritório, com sessão, ação e recurso validados em cada chamada |
| Advogado interno | Cadastrar/consultar leads; enviar e ler PDFs/documentos | Escopo interno do escritório, com sessão, ação e recurso validados em cada chamada |
| Comercial interno | Sem acesso implícito a leads ou documentos por ter esse perfil | Só entra no rodízio enquanto a conta estiver ativa; atribuição e leitura continuam sujeitas aos papéis e ações correspondentes |
| Contato de parceiro | Cadastrar/consultar leads; enviar documentos; enviar e ler PDFs | Somente atendimentos do próprio parceiro e ações incluídas na concessão versionada do contato |

Para os contatos de parceiro, as ações de lead são grants distintos `leads/lead/create` e `leads/lead/read`; documentos usam `documents/document/upload` e `documents/document/read`. Cada chamada verifica o grant efetivo vigente e restringe a attendance ao parceiro autenticado. A concessão de leitura não autoriza classificação de documento.

Esta matriz não concede outras ações implicitamente. “E afins” não é um conjunto de permissões; qualquer ação adicional precisa de concessão explícita e de um teste correspondente. Somente administradores podem configurar o modo de atribuição ou atribuir/reatribuir manualmente um lead, e o destino precisa ser um usuário interno ativo com perfil explícito `commercial`. A classificação de documentos continua sem papel/grant aprovado e deve falhar fechada.

## Autenticação de contato de parceiro por código de e-mail

O primeiro acesso e os acessos seguintes de um contato de parceiro ativo usam o mesmo fluxo sem senha. A equipe interna registra o nome e o e-mail do contato e configura o nível e o acesso antes de ativá-lo. A confirmação do e-mail ocorre quando o próprio contato solicita e consome um código enviado àquela caixa; não há convite de ativação com senha nem recuperação de senha para parceiro.

| Método e rota | Entrada → saída | Autorização e falhas |
| --- | --- | --- |
| `POST /auth/partner-code/request` | `{ email }` → `202` ou `404` | Pré-login, CSRF e limites por IP/e-mail; `404` para e-mail sem conta parceira; contato/parceiro inativo ou contato sem acesso válido mantém `202`; somente contato elegível recebe e-mail |
| `POST /auth/partner-code/verify` | `{ email, code }` → `200` perfil mínimo, cookie de parceiro e CSRF renovado | Pré-login, CSRF e limites de tentativa; exige código vigente, não consumido, não substituído e vinculado ao e-mail/contato/audiência; contato e parceiro devem estar ativos; `400/401/429` genéricos |
| `POST /auth/internal/login` | `{ email, password }` e CSRF inicial → `200` perfil mínimo, cookie interno e CSRF renovado | Somente dashboard/equipe interna; conta `active`; falha genérica `401`, validação/CSRF `400`, limite `429` |
| `POST /auth/internal/activate` | token de ativação interno e nova senha → `204` | Pré-login, CSRF e limite; apenas conta interna previamente criada; validade/finalidade vigentes e consumo atômico; falha genérica `400`; não emite sessão |
| `POST /auth/internal/password-recovery` | e-mail → `202` neutro | Pré-login, CSRF e limite; somente conta interna elegível recebe mensagem; não revela existência/estado e nunca cria conta |
| `POST /auth/internal/password-reset` | token Identity, e-mail e nova senha → `204` | Somente conta interna; token vigente; falha genérica `400`; invalida sessões/stamp e não autentica automaticamente |
| `POST /auth/logout` | sem corpo → `204` | Requer sessão e CSRF; revoga sessão e vínculos push, apaga cookie e limpa dados locais mesmo se a rede falhar |
| `GET /auth/session` | sem corpo → usuário, audiência, `permissionsVersion`, validade e `visibleMenus` atuais do contato parceiro (lista vazia para equipe interna) | `401` se sessão/conta/parceiro inválido; `no-store`; `visibleMenus` são somente dicas de navegação e nunca concedem acesso; sem credenciais, stamp ou políticas internas |
| `GET /auth/csrf` | sem corpo → token inicial/renovado | Anônimo de mesma origem, `no-store`; não autentica |

O e-mail de acesso traz identidade visual Justina, um link que abre diretamente a etapa de código com o e-mail cadastrado preenchido e um código de uso único válido por dez minutos. O link não autentica nem carrega o código; o contato digita o código recebido para iniciar a sessão. Solicitar um novo código invalida o anterior. Um código inválido, expirado, consumido, substituído ou de outra conta nunca cria sessão. A resposta inicial não permite inferir se o e-mail existe.

Cada código é numérico, tem ao menos seis dígitos, é gerado com fonte criptográfica e armazenado no registro de validação somente como digest com chave (HMAC). A quantidade de falhas consecutivas é limitada por conta/e-mail (cinco inicialmente); solicitar um novo código não zera falhas ocorridas nos últimos 15 minutos (`AttemptLimitWindow`), e um consumo bem-sucedido ou 15 minutos sem nova falha reiniciam a contagem. Pedidos e tentativas também são limitados por IP e e-mail. Mensagem e código para repetição de envio ficam somente em envelope cifrado Data Protection, removido após aceitação SMTP ou expiração; tokens/códigos não aparecem em logs, telemetria, query string, Cache API, IndexedDB ou localStorage. Aceitação SMTP não significa leitura/entrega final. A página usa CSRF pré-login e respostas `no-store`.

## Identidade, sessão e revogação no hospedeiro

ASP.NET Core Identity com EF/Npgsql fica no hospedeiro e autentica a equipe interna por senha. O adaptador de parceiros usa código por e-mail e cria a mesma sessão revogável sem persistir senha para o contato. `AppIdentityUser` liga a identidade técnica ao usuário administrativo opaco; `AdminCore` não herda tipos Identity e não depende de EF/Supabase. Não publicar `MapIdentityApi`, `/register` ou bearer/refresh na PWA.

`InternalAccountInvitation` é exclusivo do provisionamento interno: token aleatório de 32 bytes, digest SHA-256, usuário, propósito, revisão, expiração, consumo e revogação. Um POST atômico define a senha inicial e ativa a conta interna; reenvio invalida a emissão anterior. `PartnerAccessCode` tem finalidade de login, digest HMAC, `issuedAt`, expiração de dez minutos, contador/limite de tentativas, `LastFailedAt`, consumo e revogação. Reenvio invalida qualquer código vigente anterior para o mesmo contato e carrega falhas enquanto a última tentativa ocorreu há menos de `AttemptLimitWindow`. Ao atingir cinco falhas, a solicitação continua neutra (`202`) e não envia código novo até completar 15 minutos sem falha; nesse momento a contagem pode recomeçar. Um consumo bem-sucedido também zera a contagem e `LastFailedAt`. Ambos ficam no host, fora do AdminCore.

| Parâmetro configurável do host | Valor inicial |
| --- | --- |
| Sessão | 8 h absolutas, sem sliding nem “lembrar-me” |
| Cookies | Sessão do navegador; Secure, HttpOnly, host-only, SameSite=Lax |
| Falhas de senha interna | 5 tentativas; bloqueio temporário de 5 min |
| Código de parceiro | 10 min, uso único, mínimo de 6 dígitos; máximo inicial de 5 falhas consecutivas por conta/e-mail; nova emissão não zera falhas ocorridas nos últimos 15 min (`AttemptLimitWindow`) e revoga o código anterior; após 15 min sem falha ou consumo bem-sucedido, a contagem recomeça |
| Ativação interna | 24 h, emissão vigente única e consumo único |
| Recuperação interna | 1 h; sucesso invalida sessões/stamp |
| Pedido/verificação de código | Limites configuráveis por IP e endereço de e-mail, com `Retry-After`; `AttemptLimitWindow` também define o cooldown deslizante de 15 min desde a última falha por conta/e-mail |
| Verificação de sessão, usuário, parceiro e concessões | Toda requisição autenticada, antes da execução |

Cookies `__Host-Justina.Dashboard` e `__Host-Justina.Partner` e seus esquemas são distintos; têm Path=/ e não usam Domain. O proxy confiável determina a origem/audiência permitida e substitui cabeçalhos encaminhados externos. AuthSession guarda ID opaco no ticket e estado/validade no servidor; logout ou bloqueio invalidam cópias reapresentadas. A autorização de recurso é reconsultada no handler e antes de efeito externo pendente. Administração exige uma sessão interna ativa validada e o papel Identity persistido `administrator`; a checagem de associação consulta as tabelas Identity em cada requisição, sem confiar em claims de papel antigos no cookie. `bootstrap-admin` é a única fonte especificada para atribuir esse papel ao administrador inicial; `POST /users` provisiona conta convidada sem papel administrativo.

O key ring Data Protection persiste fora do contêiner, é protegido e compartilhado somente entre réplicas compatíveis do mesmo ambiente. Chaves/separação de propósitos protegem cookies e envelopes de e-mail. Reinício legítimo não deve perder sessões vigentes nem envelope ainda pendente.

## CSRF, falhas e entrega de mensagens

Validar CSRF antes de todo comando JSON ou upload, incluindo login, pedido/verificação de código, ativação e recuperação/reset internos. Token inicial vem de GET de mesma origem e é renovado após login. Ausente, inválido ou de sessão anterior: `400` sem mutação. Não depender apenas de SameSite.

Erros usam `400 ValidationProblemDetails` por campo, `401` autenticação, `403` autorização, `404` para recursos não encontrados, `409` concorrência, `429` com `Retry-After` e `500 ProblemDetails` sanitizado. A recuperação interna permanece neutra; o pedido de código parceiro informa a ausência de cadastro. Nunca retornar ou registrar senha, hash, stamp, código, token, URL secreta, cookie ou stack trace.

MailKit envia SMTP com TLS e segredos injetados; Mailpit captura e-mails apenas em dev/test. A outbox genérica guarda referência, não token em claro. `IdentityMessageDelivery` mantém envelope cifrado para repetição, registra tentativas e expiração, e remove o envelope após aceitação SMTP ou expiração. Falhas ficam consultáveis pelo administrador sem indicar que mensagem chegou ao destinatário.

## Validação exigida

Testar cada rota/verbo e CSRF no pipeline real; administração de parceiro PF/PJ, múltiplos contatos, nível reutilizável, ajuste de recursos/ações/menus, prévia e bloqueio de concessão acima do teto; menus não concedem autorização; link direto e escopo cruzado negados. No fluxo parceiro: e-mail desconhecido com aviso e conhecido/inativo com resposta neutra, e-mail real no Mailpit, primeiro e novo acesso, código válido/inválido/expirado/consumido/substituído, tentativas excedidas, replay e consumo concorrente; bloqueio/redução refletem na próxima requisição. No fluxo interno: senha correta/incorreta, ativação/reenvio, bloqueio, recuperação sem enumeração, público incorreto, cookie expirado, replay após logout e reinício com key ring persistido. SMTP é capturado no Mailpit; AdminCore e host de referência usam adaptadores próprios sem depender de Identity/EF/Supabase.

Rastreio: US1, FR-001–FR-008, FR-051–FR-054 e SC-005/SC-014/SC-015. [Arquitetura](../architecture.md), [pesquisa](../research.md#9-identidade-e-provisionamento-no-hospedeiro), [notificações](notifications.md).
