# Contrato de notificações e inscrições push — entrega inicial

Base `/api/v1`; somente equipe interna e parceiros comerciais. Avisos são genéricos e levam a ação autorizada; não contêm nome, motivo, pendência textual, ata, PDF, minuta, token ou URL de arquivo. As duas origens têm service worker, permissão, inscrições e chaves VAPID independentes por ambiente. Notificações não substituem pendências e histórico da API.

## HTTP

| Método e rota | Entrada/saída | Autorização e falhas |
| --- | --- | --- |
| `GET /notifications/preferences` | Preferências por evento/canal | Sessão e público atuais; 401/403 |
| `PUT /notifications/preferences` | Preferências e expectedVersion → 200 revisão | Sessão + CSRF; não altera permissão nativa do navegador; 400/409 |
| `GET /notifications/push/configuration` | publicKey, vapidKeyId e disponibilidade da área | Sessão na origem aprovada; no-store; nenhuma chave privada |
| `PUT /notifications/push/subscriptions` | endpoint, expirationTime nullable, keys.p256dh/auth e vapidKeyId → 200 subscriptionId/estado | Sessão + CSRF; ator/público/origem vêm do servidor; 400 inválido, 409 endpoint associado a outra conta |
| `GET /notifications/push/subscriptions` | Metadados das inscrições próprias: ID, área, estado e datas | Sessão; não retornar endpoint/auth/chaves; 401/403 |
| `DELETE /notifications/push/subscriptions/{id}` | Revogação idempotente → 204 | Proprietário autenticado + CSRF; 404 para inscrição alheia; administração excepcional somente com ação explicitamente concedida |

Para equipe interna, `GET /notifications/preferences` também apresenta `lead.registered`, `meeting.requested`, `meeting.forwarded`, `meeting.participant.assigned` e `meeting.scheduled` no canal `push` quando ainda não existe uma preferência salva. As notificações de encaminhamento/atribuição para reunião aparecem como obrigatórias e não podem ser desativadas; são enfileiradas para cada inscrição push ativa do comercial escolhido. Os outros avisos continuam sujeitos a preferência ativa e inscrição válida. Sem inscrição ativa não há endpoint para envio push, mas o e-mail de encaminhamento continua sendo enviado. Push permanece genérico e não substitui o CRM em tempo real.

Não aceitar userId, partnerId ou origem arbitrária no corpo como autorização. Uma conta pode possuir várias inscrições, mas o mesmo endpoint não tem associação ativa a duas contas. A sessão que registrou o vínculo fica identificada para revogação de logout. Nenhuma rota concede acesso de cliente final.

## Permissão e ciclo por origem

1. Após login, ação explícita ‘Ativar notificações neste dispositivo’ solicita permissão e subscribe com userVisibleOnly=true e chave pública VAPID da origem. Não exibir pedido automaticamente nem insistir após negação. Permissão negada oferece orientação e conserva a interface utilizável.
2. Enviar inscrição pela API autenticada. Reconciliar getSubscription e vínculo do servidor após login da mesma conta, retorno online e abertura das preferências; pushsubscriptionchange ajuda, mas não é requisito exclusivo de recuperação.
3. Logout online revoga AuthSession e inscrições associadas a ela no servidor, cancela inscrição nativa e fecha notificações da origem. Uma falha de DELETE explícito não mantém vínculo ativo se o logout foi confirmado. Troca de conta cancela inscrição anterior; nova conta exige sua própria opção e nova inscrição, sem reatribuição silenciosa.
4. Offline, cancelar inscrição nativa/limpar dados locais quando possível e comunicar que a revogação remota não pôde ser confirmada. Ao reconectar, reconciliar antes de reutilizar. O worker revalida usuário, parceiro, preferência quando opcional, sessão/vínculo ativo e recurso antes do envio; mensagem já aceita pelo provedor pode continuar em trânsito e permanece genérica.
5. Em renovação/expiração ou rotação VAPID, registrar a inscrição vigente, invalidar o vínculo antigo e preservar evidência. Não depender de tarefa em segundo plano sem sessão/CSRF para associar conta.

Material nativo PushManager e cookie HttpOnly são administrados pelo navegador. O aplicativo não copia endpoint, auth, chave privada, token ou credencial para IndexedDB, localStorage, Cache API ou resumos opcionais de FR-047. No servidor, endpoint/auth são capacidades de envio cifradas, com logs sanitizados e acesso restrito.

A configuração VAPID usa os mesmos caminhos lógicos por área: `Notifications:Push:Internal:Vapid:KeyId`, `Notifications:Push:Internal:Vapid:PublicKey`, `Notifications:Push:Internal:Vapid:PrivateKey` e `Notifications:Push:Internal:Vapid:Subject`; na origem parceira, substituir `Internal` por `Partner`. As origens têm pares independentes. `PublicKey` contém a chave P-256 não comprimida em base64url sem padding; `PrivateKey` contém o escalar P-256 de 32 bytes no mesmo formato e permanece somente em secret/configuração do servidor. `KeyId` identifica a versão ativa e permanece estável enquanto ela estiver ativa; muda na rotação. `Subject` é URI de contato VAPID com esquema `mailto:`. A configuração pública retorna `publicKey`, `vapidKeyId` e `available`, nunca `PrivateKey`.

## Envio, recebimento e clique

Intenção única por evento/destinatário/inscrição/canal, referenciada pela outbox durável. O adaptador WebPushAdapter encapsula Lib.Net.Http.WebPush/HttpClient; VAPID privado vem de secrets e a versão da biblioteca é fixada/auditada no build. Desabilitar AutoRetryAfter para evitar retry oculto/dobrado; o worker controla limites, atraso, jitter e próxima tentativa persistidos. TTL inicial de transporte: 1 h configurável; expiração do aviso não exclui pendência de negócio.

| Resultado de transporte | Estado/ação |
| --- | --- |
| 201 do serviço Web Push | accepted; não afirmar entrega, exibição ou leitura |
| 404/410 | Revogar inscrição e interromper retry |
| 429 | Respeitar Retry-After dentro do prazo e limite de tentativas |
| Timeout/5xx | Retry persistente limitado; resultado pode ser unknown; nunca criar outra intenção por repetição do comando |
| Configuração/permissão inválida ou prazo sem envio | failed/expired com diagnóstico sanitizado e pendência preservada |

`delivered` só é usado quando existir evidência específica confiável do canal; push padrão sem recibo permanece accepted/unknown. Não prometer exatamente uma entrega externa após timeout/crash. ID/tag estáveis e substituição de notificação visível reduzem duplicatas; a idempotência de publicação da lista e da intenção continua obrigatória.

Payload contém versão e notificationId opaco, título/corpo genéricos e rota interna permitida. O handler push usa event.waitUntil e showNotification; não busca documento nem persiste payload. notificationclick fecha o aviso e abre/focaliza somente a própria origem. A página valida sessão atual, destinatário, parceiro e recurso antes de carregar o atendimento; conta trocada, permissão revogada ou sessão expirada não revelam dados. Não aceitar returnUrl externa ou URL assinada de Storage no payload.

Mensagens privadas Teams de usuários internos seguem preferências e reautorização, com adaptador Graph e permissões operacionais próprias verificadas no tenant. No fluxo de sugestões do parceiro, o comercial cria o link no Teams; o Justina exige e salva o link HTTPS e envia o convite iCalendar por e-mail, sem criar reunião nem evento de calendário Outlook. `MAIL_FROM` fornece o remetente global `controladoria@advgoulart.com.br` para todos os e-mails da API e do worker, inclusive códigos de acesso. Push/e-mail não substituem as evidências de recebimento exigidas por SC-002. Eventos que disparam avisos e frequência de lembretes são configuração aprovada do escritório, não inventados por este contrato.

## Saída de rede e SSRF

Endpoint de inscrição é entrada não confiável usada em requisição de saída: exigir URL HTTPS absoluta/443, sem userinfo/fragmento, tamanhos/chaves válidos e hostname em allowlist versionada dos provedores suportados. Sem wildcard genérico ou redirects. Validar A/AAAA e conectar somente a IP público aprovado no próprio transporte/proxy de saída, sem nova resolução não verificada entre validação e conexão, preservando hostname/SNI e TLS. Bloquear loopback, redes privadas, link-local e metadata também após resolução. Rate limit de inscrição/envio e logs sem endpoint/auth/chaves ou exceções brutas.

A allowlist atual é a versão 1 e aceita somente estes hostnames exatos: `fcm.googleapis.com`, `push.services.mozilla.com`, `updates.push.services.mozilla.com` e `web.push.apple.com`. Não aceitar outros subdomínios, IPs literais ou provedores por inferência de sufixo; adicionar um provedor exige revisão e incremento da versão. Resolver A/AAAA uma vez por tentativa, rejeitar o conjunto inteiro se qualquer resposta não for pública e abrir a conexão TCP somente para um endereço aprovado. O handler não usa proxy nem segue redirects; TLS continua validando certificado e hostname com SNI do endpoint.

Limites de entrada do transporte: URL até 4.096 caracteres, `p256dh` até 128 caracteres base64url representando uma chave P-256 não comprimida válida, `auth` até 64 caracteres base64url representando 16 bytes, payload até 4.096 bytes UTF-8, chave VAPID até 128 caracteres e `Subject` até 256 caracteres. A biblioteca `Lib.Net.Http.WebPush` fica em versão fixada e `AutoRetryAfter=false`; retry é persistido pelo worker. A classificação do adaptador é `201 → accepted`, `404/410 → subscription gone`, `429 → rate limited` com `Retry-After` limitado a 24 h, `timeout/5xx → unknown` para retry persistente e demais status não aceitos → `failed`. Respostas de erro, endpoint, chaves e payload não entram em diagnósticos.

## Matriz e provas

Gate de implementação registra versões testadas de Chrome/Edge/Firefox/Safari desktop e Chrome Android com detecção de recursos. Para iOS/iPadOS, Web Push requer versão compatível a partir de 16.4 e PWA adicionada à Tela de Início; testar permissão e recebimento em aparelho físico. Em browser sem suporte, orientar instalação/configuração e manter pendências disponíveis na interface. Não declarar sucesso do gate móvel apenas por emulação Playwright.

Testes HTTP por rota/verbo, CSRF, origem/conta/parceiro, endpoint alheio, conflito de associação e revogação. Testes unitários de preferência, prazo, idempotência e classificação dos resultados; teste de worker reiniciado e resultado externo incerto sem duplicar intenção. Simular 201/404/410/429/timeout/5xx e ataques SSRF, redirects e DNS rebinding. Browser cobre gesto, negação, inscrição/renovação, logout/troca de conta, payload sem dados jurídicos e clique reautorizado. Gate externo comprova recebimento real nas duas origens e no iPhone/iPad físico.

Rastreio: US1/US9 e avisos de US2–US5; FR-003–FR-007, FR-028–FR-030, FR-044–FR-050; SC-005/SC-011–SC-013. [PWA](pwa.md), [acesso](access.md), [pesquisa](../research.md#11-inscrições-transporte-e-recebimento-de-push).
