# Contrato das duas experiências PWA — entrega inicial

| Aspecto | Dashboard interno | Área dos parceiros |
| --- | --- | --- |
| Origem/escopo planejado | `https://dashboard.<domínio>/`, manifesto e service worker exclusivos | `https://parceiros.<domínio>/`, manifesto e service worker exclusivos |
| Uso primário | Desktop: fila, filtros, estado, pendências, administração autorizada | Móvel: atendimentos do parceiro obrigatório desde o cadastro, itens pendentes, upload PDF online |
| Instalação | CTA/instrução de instalação quando o navegador permitir; instrução manual acessível quando não oferecer prompt | Mesmo comportamento, com orientação para tela inicial em navegador móvel compatível |
| Atualização | Assets com hash instalados em cache novo; aviso de versão pronta; ativação após fechar abas controladas; versão anterior se instalação falhar | Mesmo ciclo, cache e atualização independentes |
| Offline sem opt-in | Shell, navegação genérica e explicação da conexão; nenhum dado de atendimento | Igual |
| Offline com opt-in | Resumos mínimos autorizados e cifrados, após segredo local, com aviso de data/possível desatualização | Igual; layout em coluna e alvos de toque adequados |

## API de resumos e armazenamento

`GET /api/v1/offline-summaries` exige sessão online e retorna apenas `{ permissionsVersion, syncedAt, expiresAt, items: [{ localAlias, stage, status, pendingCount }] }`. O cliente cifra o payload imediatamente e não guarda resposta em HTTP/Cache API. `localAlias` é um identificador opaco, estável para aquele usuário e atendimento, não nominativo e exibível offline; o servidor mantém a associação com o atendimento para reconciliar a lista após reconexão. Nenhum ID ou referência do atendimento no servidor é persistido no dispositivo. `permissionsVersion` e os instantes são metadados técnicos cifrados no envelope, sem ampliar os campos exibíveis do resumo definidos em FR-047. `expiresAt = syncedAt + 24h`, sem renovação offline. Uma perda de permissão remove o alias da resposta e incrementa `permissionsVersion`. `Cache-Control: no-store`; 401/403 obrigam apagar dados do usuário afetado antes de exibir.

**Consentimento**: controle explícito desmarcado por padrão, com resumo dos campos guardados, prazo, risco em dispositivo compartilhado e limite da revogação remota offline. A opção é local à origem, conta e dispositivo. Ativar exige sessão atual e segredo local fornecido na ocasião; `IndexedDB` armazena somente ciphertext, salt/nonce, parâmetros KDF, versão e metadados mínimos para expiração. O segredo e a chave derivada vivem somente em memória. Ao reabrir offline, pedir segredo; não usar senha de login como segredo local por padrão. Revogar, logout, trocar usuário ou expirar apaga registros e chave. Falha de escrita/quotas ou segredo perdido mostra falha e permite limpar/recomeçar online. Nunca sincronizar um resumo antigo para o servidor como atualização.

**Cache de service worker**: inspecionar `service-worker-assets.js` de cada build publicado e usar allowlist no `onInstall` (`.wasm`, assemblies, CSS, JS, ícones, fontes locais, offline shell); o manifesto gerado não é a allowlist. Registrar o worker com `updateViaCache: 'none'`. O fallback de navegação para `index.html` cobre apenas rotas da PWA; login, logout, callback, `/api`, downloads e páginas servidas pelo servidor seguem pela rede e nunca retornam o shell em substituição. Respostas da API, HTML com dados, PDFs, URLs de Storage, tokens, links de Teams e payload de push não entram no Cache API. `Cache-Control: no-store` nas respostas autenticadas. Notificação push contém somente ação genérica/ID opaco; recebimento e clique são tratados pelo worker da própria origem conforme [notifications.md](notifications.md), com sessão e autorização atuais antes de buscar dados. [Blazor PWA](https://learn.microsoft.com/aspnet/core/blazor/progressive-web-app/?view=aspnetcore-11.0).

**Conexão e ação**: indicador textual online/offline e última sincronização; botões dependentes do servidor indisponíveis offline com explicação. A API continua exigindo confirmação/validação de negócio, então não há fila de operações. Ao reconectar, validar sessão e revisão de permissões, limpar dados revogados, atualizar resumos elegíveis, só então exibi-los. Mudança de conta limpa antes do próximo login. Acessibilidade: foco visível, labels, feedback `aria-live` adequado, contraste e etapa/estado em texto, sem depender apenas de cor; testes desktop e viewport móvel.

**Comandos online**: clientes enviam token CSRF válido no header em login, criação, edição, upload e exclusão; a API verifica o token antes de qualquer alteração, também para JSON e `DELETE`. O token inicial é obtido de mesma origem e renovado após login. Resposta 400 por token ausente/inválido não altera o estado do atendimento. Ver [contrato de acesso](access.md).

**Compatibilidade de versão**: `GET /api/v1/client-policy` informa `minimumDashboardVersion` e `minimumPartnerVersion` sem dados sensíveis. Cada cliente inclui sua versão nos comandos; quando abaixo do mínimo, a API responde 426 `ProblemDetails` e a PWA pede atualização antes de repetir, preservando apenas leitura offline dentro do prazo já autorizado. Contratos compatíveis continuam aceitos durante o ciclo normal de atualização do service worker.

## Critérios de validação

- Instalar e abrir ambas; desligar rede antes e durante download de atualização; versão anterior permanece funcional como shell e update pronto é anunciado.
- Em ambas as origens, inspecionar manifesto/cache do build publicado, `updateViaCache: 'none'`, deep link offline, exclusão de navegação auth/API do fallback e ativação de nova versão com múltiplas abas.
- Sem opt-in, inspecionar Cache API/IndexedDB e verificar ausência de atendimentos. Com opt-in, inspecionar que só ciphertext e metadados técnicos ficam em IndexedDB; não há PDF, ata, nome, e-mail ou token.
- Expirar relógio simulado em 24 h, revogar opção, fazer logout/trocar conta; conteúdo desaparece. Revogar acesso no servidor durante offline; ao reconectar, limpar antes de exibir; sem reconexão, expirar localmente.
- Falha de IndexedDB/quota, senha errada e navegador sem suporte: informar perda/indisponibilidade e não apresentar dados falsamente persistidos.
- Testar navegação por teclado/leitor de tela e tamanhos desktop/móvel; verificar orientação clara em conexão ruim e ação sem confirmação.

Rastreio: US9, FR-044–FR-050, SC-011–SC-013; segregação FR-003–FR-006 e SC-005. Acessibilidade dos fluxos essenciais é validada pelos roteiros de [quickstart.md](../quickstart.md).

## Acesso e notificações

As únicas jornadas autenticadas são dashboard da equipe interna e portal de parceiros comerciais. A equipe interna usa formulário de login por senha e ativação/recuperação próprias. O contato de parceiro usa a página de acesso com e-mail previamente cadastrado, código de uso único enviado por e-mail (dez minutos) e entrada manual do código; o mesmo fluxo vale no primeiro e nos próximos acessos. A mensagem leva um link simples para a página, sem autenticar por clique nem carregar segredo na URL. Não há cadastro público nem página de cliente final. Dados/horários/respostas desse cliente são registrados por usuário autorizado. Convites internos não concedem acesso a atendimentos.

Cada PWA implementa pedido de permissão por gesto, subscribe/getSubscription/unsubscribe, registro/reconciliação pela API com CSRF, push e notificationclick. Permissão negada/não suportada recebe orientação acessível sem impedir consultar pendências. Opt-in de push é distinto do opt-in de resumos offline; conceder um não concede o outro.

No logout online, servidor revoga sessão e vínculos push associados e o browser cancela inscrição/fecha avisos; na troca de conta, não transferir endpoint nem consentimento da conta anterior. Offline, limpar/cancelar nativamente quando possível e informar que a revogação remota não foi confirmada. Um aviso em trânsito continua genérico. Clique na conta errada ou com acesso revogado não carrega dados.

Inscrição nativa PushManager e cookie HttpOnly são administrados pelo navegador; não copiar credenciais ou endpoint/auth para IndexedDB/localStorage/Cache API. Somente chave pública VAPID pode ser fornecida à PWA; chave privada e capacidades de envio persistem protegidas no servidor. Notificações exibidas pelo sistema operacional permanecem sem dado jurídico ou pessoal.

Testar instalação/atualização e push nas duas origens e públicos, incluindo autorização de criação de lead/agendamento/registro de resposta somente conforme concessões do host. Para iOS/iPadOS, exigir app na Tela de Início e dispositivo físico compatível no gate de push; registrar versão do sistema/browser e resultado de negação, revogação, logout e recebimento em segundo plano.
