# Contratos de acesso — entrega inicial

Base `/api/v1`; JSON UTF-8 camelCase, timestamps UTC ISO 8601, IDs opacos e respostas no-store. Somente equipe interna e parceiros comerciais previamente provisionados acessam a Justina. Cliente final é dado do atendimento, sem conta, cadastro público, portal ou acesso temporário. Abrir reunião Teams ou assinar na Clicksign não muda essa fronteira.

## Identidade, provisionamento e ativação

ASP.NET Core Identity com EF/Npgsql fica no hospedeiro. `AppIdentityUser` guarda credenciais e vínculo ao identificador administrativo; `AdminCore.User` não herda tipos Identity e recebe um `IdentityAdapter` neutro. Login usa e-mail normalizado único e senha; UserManager/SignInManager fazem hashing e verificação. Não publicar o conjunto MapIdentityApi, `/register` ou bearer/refresh na PWA.

| Método e rota | Entrada → saída | Autorização e falhas |
| --- | --- | --- |
| `POST /users` | e-mail, público internal/partner, partnerId quando parceiro e revisão → 201 conta invited e estado da solicitação de ativação | Administrador interno; parceiro obrigatório para conta partner; 400/403/409; nenhuma senha padrão nem token no retorno |
| `POST /users/{id}/activation` | revisão esperada → 202 nova emissão solicitada | Administrador; revoga convite anterior; conta ativa não recebe concessão nova; 400/403/404/409 |
| `POST /auth/activate` | invitationToken e nova senha → 204 | Pré-login, CSRF e rate limit; conta já criada, propósito/revisão/validade vigentes; consumo atômico; token inválido, expirado ou usado gera falha genérica 400; não emite sessão |
| `POST /auth/login` | e-mail, senha e CSRF inicial → 200 perfil mínimo, cookie e CSRF renovado | Público permitido para a origem; conta ativa; falha genérica 401, campos/CSRF 400 e limite 429 |
| `POST /auth/logout` | sem corpo → 204 | Requer sessão e CSRF; revoga AuthSession e vínculos push dessa sessão, apaga cookie; cliente limpa resumos e inscrição nativa mesmo se a rede falhar |
| `GET /auth/session` | sem corpo → userId, audience, permissionsVersion e expiresAt | 401 se sessão/conta inválida; no-store; não retornar credenciais, stamp ou política interna |
| `GET /auth/csrf` | sem corpo → token inicial ou renovado | Anônimo de mesma origem, no-store; não autentica |
| `POST /auth/password-recovery` | e-mail → 202 neutro | Pré-login, CSRF e rate limit; somente conta provisionada elegível pode gerar mensagem; não revelar existência, estado ou papel e nunca criar conta |
| `POST /auth/password-reset` | token Identity de recuperação, e-mail e nova senha → 204 | Pré-login, CSRF e rate limit; validade/finalidade e estado; falha genérica 400; após sucesso invalida stamp/sessões e não autentica automaticamente |
| `GET /users` | filtro/paginação → metadados administrativos | Administrador; 401/403 |
| `PATCH /users/{id}` | dados/estado e revisão → usuário/revisão | Administrador; bloqueio revoga convites e sessões; 400/403/404/409 |
| `GET/POST /partners` | filtro/cadastro → 200 lista ou 201 parceiro | Administrador; 400/403/409 |
| `PATCH /partners/{id}` | estado/escopo e revisão → parceiro/revisão | Administrador; redução incrementa revisão e afeta autorização na próxima requisição; 400/403/404/409 |
| `PUT /users/{id}/permissions` | concessões e revisão → nova versão | Administrador; concessão não excede escopo do parceiro; 400/403/409 |
| `GET /access/catalog` | sem corpo → módulos/ações do hospedeiro | Administrador; separa ações de IA por finalidade; 403 sem permissão |

`GET/POST` representa dois pares rota/verbo, com testes próprios. O catálogo distingue criar lead, consultar/confirmar/reagendar reunião e registrar resposta externa da proposta, além de administração e ações de IA. Login sozinho não concede essas ações: o administrador configura as concessões dentro do escopo aprovado.

Convite de ativação é exclusivo de conta já provisionada e de público/origem aprovados. Token aleatório de 32 bytes por RNG criptográfico; AccountInvitation guarda digest SHA-256, usuário, propósito account_activation, revisão, expiração, consumo e revogação. Reenvio invalida emissão anterior. GET apenas abre formulário; POST com token + CSRF define senha por Identity, confirma controle do e-mail e ativa a conta na mesma transação, uma vez sob concorrência. Token fica em memória durante a interação, é removido da URL antes de telemetria e não vai a logs, Cache API, IndexedDB ou localStorage.

O job `bootstrap-admin`, após migração, usa configuração secreta de e-mail e uma marca única de bootstrap no banco para criar somente o primeiro administrador e solicitar ativação. Concorrência entre jobs não cria dois administradores; se já houver um, o job recusa nova concessão automática. Não há rota de bootstrap, senha padrão, seed administrativo em todo startup nem impressão de convite/credencial em logs. Se o convite inicial expirar antes da primeira ativação, um modo operacional explícito de reenvio só pode rotacionar o convite da mesma identidade invited registrada na marca de bootstrap, sem alterar e-mail, criar conta ou conceder novo papel; depois da primeira ativação, o fluxo administrativo normal assume esse controle.

## Sessão, revogação e parâmetros técnicos

| Parâmetro configurável do host | Valor inicial |
| --- | --- |
| Ticket | 8 h absolutas, sem sliding e sem lembrar-me |
| Cookie | Sessão do navegador; Secure, HttpOnly, host-only, SameSite=Lax |
| Falhas de senha | 5 tentativas; bloqueio temporário de 5 min |
| Convite de ativação | 24 h; emissão vigente única e consumo único |
| Recuperação Identity | 1 h; sucesso invalida sessões/stamp |
| Verificação de sessão, stamp, usuário e parceiro | Toda requisição autenticada, antes da execução |

Cookies `__Host-Justina.Dashboard` e `__Host-Justina.Partner`, com Path=/ e sem Domain, e seus esquemas são distintos; o proxy confiável define a origem/audiência permitida e substitui cabeçalhos encaminhados recebidos do exterior. Um cookie de outro público é recusado. AuthSession tem ID opaco no ticket e estado/validade no servidor; logout e bloqueio invalidam também cópia reapresentada do ticket, não apenas o cookie do navegador. Redução de escopo passa a valer na próxima chamada; reconsultar autorização de recurso no handler e antes de efeito externo pendente.

Key ring Data Protection persiste fora do contêiner e tem proteção em repouso/acesso e backup por ambiente; réplicas compatíveis compartilham configuração, mantendo propósitos/esquemas de cookie separados. Reinício legítimo não perde sessões nem capacidade de decifrar envelopes de e-mail ainda pendentes.

## CSRF, falhas e entrega de identidade

Validar CSRF explicitamente antes de qualquer comando JSON ou upload, inclusive POST/PUT/PATCH/DELETE, login, ativação e recuperação/reset. O token inicial vem de GET de mesma origem e é renovado após login. Ausente, inválido ou de sessão anterior: 400 sem mutação. Não depender apenas de SameSite ou do registro automático do veredito CSRF do framework.

Validação usa 400 ValidationProblemDetails por campo; autenticação 401; permissão 403; recurso alheio 404 quando necessário proteger existência; concorrência 409; limite 429 com Retry-After; inesperado 500 ProblemDetails sanitizado. Não retornar nem registrar senha, hash, stamp, token, URL de convite, cookie ou stack trace.

MailKit implementa SMTP no hospedeiro com TLS e segredos injetados. Mailpit captura e-mails apenas no ambiente Docker dev/test. A outbox genérica guarda referência; IdentityMessageDelivery contém envelope cifrado Data Protection para repetir a mesma mensagem, removido após aceitação SMTP ou expiração. O registro de validação contém somente digest; token não é serializado em claro para retry. Aceitação SMTP não prova leitura ou entrega final; falha permanece consultável pelo administrador.

## Validação exigida

Teste de pipeline por rota/verbo e CSRF; senha correta/incorreta, invited/blocked, bootstrap concorrente, convite expirado/revogado/reutilizado/consumido simultaneamente, reset sem enumeração, público incorreto, cookie expirado, bloqueio/escopo na chamada seguinte, replay após logout e reinício com key ring persistido. SMTP real local é capturado no Mailpit. AdminCore e host de referência usam adaptadores próprios sem depender de Identity/EF/Supabase.

Rastreio: US1, FR-001–FR-008, FR-009–FR-013, FR-035, FR-048 e SC-005. [Arquitetura](../architecture.md), [pesquisa](../research.md#9-identidade-e-provisionamento-no-hospedeiro), [notificações](notifications.md).
