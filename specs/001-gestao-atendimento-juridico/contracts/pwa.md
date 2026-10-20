# Contrato das duas experiências PWA — entrega inicial

| Aspecto | Dashboard interno | Área dos parceiros |
| --- | --- | --- |
| Origem/escopo planejado | `https://dashboard.<domínio>/`, manifesto e service worker exclusivos | `https://parceiros.<domínio>/`, manifesto e service worker exclusivos |
| Uso primário | Desktop: fila, filtros, estado, pendências, administração autorizada | Móvel: atendimentos vinculados, itens pendentes, upload PDF online |
| Instalação | CTA/instrução de instalação quando o navegador permitir; instrução manual acessível quando não oferecer prompt | Mesmo comportamento, com orientação para tela inicial em navegador móvel compatível |
| Atualização | Assets com hash instalados em cache novo; aviso de versão pronta e ação para reiniciar; versão anterior se instalação falhar | Mesmo ciclo, cache e atualização independentes |
| Offline sem opt-in | Shell, navegação genérica e explicação da conexão; nenhum dado de atendimento | Igual |
| Offline com opt-in | Resumos mínimos autorizados e cifrados, após segredo local, com aviso de data/possível desatualização | Igual; layout em coluna e alvos de toque adequados |

## API de resumos e armazenamento

`GET /api/v1/offline-summaries` exige sessão online e retorna apenas `{ permissionsVersion, syncedAt, expiresAt, items: [{ serverReference, localAlias, stage, status, pendingCount }] }`. O cliente cifra o payload imediatamente e não guarda resposta em HTTP/Cache API. `serverReference` é opaco e só é mantido dentro do ciphertext para reconciliar; `localAlias` é não nominativo e exibível offline. `expiresAt = syncedAt + 24h`, sem renovação offline. Uma perda de permissão remove o item da resposta e incrementa `permissionsVersion`. `Cache-Control: no-store`; 401/403 obrigam apagar dados do usuário afetado antes de exibir.

**Consentimento**: controle explícito desmarcado por padrão, com resumo dos campos guardados, prazo, risco em dispositivo compartilhado e limite da revogação remota offline. A opção é local à origem, conta e dispositivo. Ativar exige sessão atual e segredo local fornecido na ocasião; `IndexedDB` armazena somente ciphertext, salt/nonce, parâmetros KDF, versão e metadados mínimos para expiração. O segredo e a chave derivada vivem somente em memória. Ao reabrir offline, pedir segredo; não usar senha de login como segredo local por padrão. Revogar, logout, trocar usuário ou expirar apaga registros e chave. Falha de escrita/quotas ou segredo perdido mostra falha e permite limpar/recomeçar online. Nunca sincronizar um resumo antigo para o servidor como atualização.

**Cache de service worker**: allowlist do build publicado (`.wasm`, assemblies, CSS, JS, ícones, fontes locais, offline shell); denylist explícita para `/api`, HTML com dados, PDFs, URLs de Storage, tokens, links de Teams e payload de push. `Cache-Control: no-store` nas respostas autenticadas. O `fetch` não intercepta API para servir resposta armazenada. Notificação push contém ação genérica/URL opaca; abrir exige sessão e autorização atuais.

**Conexão e ação**: indicador textual online/offline e última sincronização; botões dependentes do servidor indisponíveis offline com explicação. A API continua exigindo confirmação/validação de negócio, então não há fila de operações. Ao reconectar, validar sessão e revisão de permissões, limpar dados revogados, atualizar resumos elegíveis, só então exibi-los. Mudança de conta limpa antes do próximo login. Acessibilidade: foco visível, labels, feedback `aria-live` adequado, contraste e etapa/estado em texto, sem depender apenas de cor; testes desktop e viewport móvel.

**Compatibilidade de versão**: `GET /api/v1/client-policy` informa `minimumDashboardVersion` e `minimumPartnerVersion` sem dados sensíveis. Cada cliente inclui sua versão nos comandos; quando abaixo do mínimo, a API responde 426 `ProblemDetails` e a PWA pede atualização antes de repetir, preservando apenas leitura offline dentro do prazo já autorizado. Contratos compatíveis continuam aceitos durante o ciclo normal de atualização do service worker.

## Critérios de validação

- Instalar e abrir ambas; desligar rede antes e durante download de atualização; versão anterior permanece funcional como shell e update pronto é anunciado.
- Sem opt-in, inspecionar Cache API/IndexedDB e verificar ausência de atendimentos. Com opt-in, inspecionar que só ciphertext e metadados técnicos ficam em IndexedDB; não há PDF, ata, nome, e-mail ou token.
- Expirar relógio simulado em 24 h, revogar opção, fazer logout/trocar conta; conteúdo desaparece. Revogar acesso no servidor durante offline; ao reconectar, limpar antes de exibir; sem reconexão, expirar localmente.
- Falha de IndexedDB/quota, senha errada e navegador sem suporte: informar perda/indisponibilidade e não apresentar dados falsamente persistidos.
- Testar navegação por teclado/leitor de tela e tamanhos desktop/móvel; verificar orientação clara em conexão ruim e ação sem confirmação.

Rastreio: US9, FR-044–FR-050, SC-011–SC-012; segregação FR-003–FR-006 e SC-005.
