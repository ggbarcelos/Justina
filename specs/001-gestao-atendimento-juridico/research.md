# Pesquisa e decisões técnicas — 001

As decisões abaixo atendem à [spec](spec.md) e à [constituição](../../.specify/memory/constitution.md). Referências externas servem para fundamentar mecanismos; versões exatas serão fixadas quando a implementação começar. Questões de negócio permanecem em aberto sem criar regras novas.

## 1. Hospedagem e renderização das duas PWAs

**Decisão**: duas aplicações **Blazor WebAssembly standalone** em origens distintas (`dashboard.<domínio>` e `parceiros.<domínio>`), cada uma com manifesto, escopo, ícones e service worker próprios. Um proxy no host Docker serve os assets estáticos e encaminha `/api` da respectiva origem para a mesma Minimal API. Bootstrap e componentes Blazor respondem a desktop e toque móvel. A jornada do cliente com acesso temporário permanece web online.

**Justificativa**: WebAssembly executa a interface no navegador depois da instalação, permite shell offline e integração controlada com IndexedDB/Web Crypto. A documentação Microsoft distingue Interactive Server, que depende de circuito com o servidor, de WebAssembly executado no cliente, e documenta o service worker e a atualização de PWAs Blazor. Origens separadas também isolam cotas, caches e cookies dos públicos. [Render modes](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/render-modes) · [Blazor PWA](https://learn.microsoft.com/en-us/aspnet/core/blazor/progressive-web-app)

**Alternativas**: Interactive Server não sustenta a interface interativa quando a conexão falha; Interactive Auto pode mudar de execução e complica uma política única de cache e dados locais; uma única origem com rotas e service workers separados aumenta o risco de mistura de storage/cookies. SSR pode atender páginas públicas futuras, sem afetar as duas PWAs.

## 2. Instalação, atualização e cache

**Decisão**: manifestos distintos e instrução contextual para instalação em navegadores compatíveis; em iOS, instrução manual de adicionar à tela inicial, pois o prompt automático não é universal. Cache versionado somente do app shell e recursos estáticos com hash (WASM, CSS, JS, ícones, fontes locais e página offline genérica). Personalizar `service-worker.published.js` com allowlist de assets e bypass explícito de `/api`, callback de autenticação, documentos e links externos; o manifesto padrão de assets não equivale a essa allowlist. `service-worker.js` e manifesto com política de revalidação; instalação atômica da nova versão, aviso de atualização pronta e ativação após escolha/fechamento das abas, com limpeza do cache anterior. `fetch` de respostas com dados usa rede e `Cache-Control: no-store`; a regra no service worker é necessária porque esse header, sozinho, não impede gravação pela Cache API. Atualização incompleta mantém versão instalada anterior. Testar com publicação real, depois de uma primeira visita online.

**Justificativa**: corresponde ao ciclo de atualização documentado no template PWA Blazor e evita que autorização antiga continue acessível via cache HTTP. O cache do shell não concede capacidade de negócio. [Blazor PWA](https://learn.microsoft.com/en-us/aspnet/core/blazor/progressive-web-app)

**Alternativas**: cache de API para leitura offline amplia exposição jurídica e gera dados obsoletos; `skipWaiting` indiscriminado pode interromper formulários em uso.

Clientes PWA podem permanecer com bundle antigo até voltar à rede e atualizar. A API manterá compatibilidade de contrato por período de transição e anunciará uma versão mínima suportada; cliente abaixo dela deve bloquear comandos online e pedir atualização, sem usar dados antigos como se estivessem sincronizados. [Instalação de PWA](https://developer.mozilla.org/en-US/docs/Web/Progressive_web_apps/Guides/Making_PWAs_installable)

## 3. Dados locais opcionais e revogação

**Decisão**: opt-in por conta e dispositivo, desativado por padrão. O navegador armazena em IndexedDB apenas um resumo por atendimento: alias local não nominativo, etapa, estado resumido, número de pendências e carimbo de sincronização. O ID de servidor fica dentro do payload criptografado somente para reconciliar na próxima conexão; não aparece na UI offline. Criptografia via Web Crypto com AES-GCM-256, nonce aleatório de 96 bits por gravação e chave não exportável derivada do segredo fornecido pelo usuário por PBKDF2-HMAC-SHA-256, salt aleatório de 128 bits e 600.000 iterações; formato/parâmetros são versionados e medidos em dispositivos móveis antes da liberação. Segredo e chave ficam somente em memória, nunca são persistidos nem transmitidos. Desbloqueio offline exige o segredo. TTL absoluto de 24 h desde a última sincronização autorizada; não renova offline. Consentimento, revalidação e limpeza devem funcionar nas duas origens, sem compartilhar dados entre elas. [Web Crypto deriveKey](https://developer.mozilla.org/en-US/docs/Web/API/SubtleCrypto/deriveKey)

**Justificativa**: metadados mínimos ainda revelam atividade; a proteção em repouso e a curta janela reduzem risco em dispositivo compartilhado. A revogação local, logout ou troca de conta elimina o banco local dessa conta e a chave em memória. Na reconexão, comparar versão de autorização e lista permitida antes de exibir; excluir os resumos perdidos. A revogação remota enquanto o aparelho está offline só é garantida após reconexão ou expiração; documentar esse risco e validar com segurança. IndexedDB é armazenamento best effort: evicção/limites variam por navegador, então nunca será fonte única. [Quotas e evicção de armazenamento](https://developer.mozilla.org/en-US/docs/Web/API/Storage_API/Storage_quotas_and_eviction_criteria)

O TTL local depende do relógio e da integridade do dispositivo. Uma pessoa com controle do aparelho e do segredo pode manipular esse estado; a janela de 24 h é um controle de produto para dispositivos usuais, não uma garantia criptográfica contra adulteração do sistema. Se a política do escritório exigir revogação imediata mesmo offline, desativar dados locais para os perfis afetados é a alternativa segura.

**Alternativas**: `localStorage` sem criptografia expõe conteúdo e oferece menor controle; armazenamento persistente pedido ao navegador amplia a janela de retenção; cache de PDF/ata/contrato não é elegível. Não usar a senha de login como segredo local sem decisão explícita da arquitetura de identidade.

## 4. Operações sem conexão

**Decisão**: somente abrir shell, consultar resumos válidos previamente autorizados e alterar preferências visuais sem valor de negócio. Sem fila de envio e sem alegar sucesso para lead, agendamento, ata, permissões ou PDF. Todos exigem API e confirmação externa quando aplicável. Mostrar estado offline e última sincronização em texto, com foco/teclado e leitores de tela.

**Alternativas**: background sync de mutações exige idempotência, resolução de conflito, autorização atual e validação de terceiros, além do escopo da entrega inicial. Poderá ser avaliado como nova feature, não promessa implícita.

## 5. API, autenticação e limites de confiança

**Decisão**: Minimal API e handlers diretos por fatia. Cada origem PWA usa cookie de sessão `HttpOnly`, `Secure`, `SameSite` apropriado e host-only por meio do proxy `/api`, com proteção CSRF para comandos, rate limiting de login/acesso temporário e revalidação server-side de autorização por recurso. UI usa DTOs explícitos; nenhuma chave Supabase, credencial Microsoft/IA, connection string ou segredo de push aparece no bundle. A API nunca confia no conteúdo do resumo local como fonte de autoridade.

**Alternativas**: JWT duradouro em `localStorage` facilitaria acesso cross-origin, mas aumenta impacto de XSS e persistência indevida. A opção por cookie implica proxy de mesma origem e endpoint CSRF formalizado nos contratos.

## 6. PostgreSQL, EF Core, Storage e ambientes

**Decisão**: uma origem canônica de migrações EF Core do schema Justina, aplicadas por migration bundle/job explícito antes de liberar a API; nada de `Migrate()` concorrente em cada réplica e nenhuma migração EF nas tabelas `storage` geridas pelo Supabase. Banco PostgreSQL e Supabase Storage separados em dev, test, homolog e prod; objetos privados por ambiente, chaves de objeto aleatórias, metadados de vínculo no banco. A API faz upload/download por proxy servidor que usa credencial privada do ambiente e autoriza cada solicitação antes de transferir bytes. Preferir secret key `sb_secret_...` do ambiente no backend, usando chave legada `service_role` apenas se a versão local fixada exigir; a secret key não é JWT e deve seguir a autenticação documentada pelo Supabase Storage. Nenhuma URL pública, signed URL para PDF sensível ou chave privada vai ao browser. Bucket `justina-documents-<ambiente>` privado para PDFs e outro bucket privado `justina-artifacts-<ambiente>` se versões de ata/minuta forem arquivos; ambos com limites de tipo/tamanho configurados e política default deny. Como a chave privada de serviço ignora RLS, a autorização por recurso na API é obrigatória e testada; não contar RLS como segunda barreira nesse fluxo. A stack local será um recorte fixado do Compose self-hosted oficial, com PostgreSQL, Storage e suas dependências, incorporado ao Compose do Justina. Ambientes dev/test terão projetos Compose, portas, redes e volumes distintos.

**Justificativa**: Supabase recomenda buckets privados e explica que secret/service keys ignoram RLS; por isso a credencial só cabe ao backend, com autorização por recurso e auditoria. O Compose self-hosted exige dependências e inicialização próprias do Storage, que serão versionadas; a alternativa CLI cria outra stack Docker e não combina diretamente com serviços `db`/`storage` do nosso Compose. Para migrações remotas, usar credencial separada e conexão direta PostgreSQL; validar IPv6 ou add-on IPv4 do host. A conexão de runtime pode usar session pooler quando necessária; evitar transaction pooler até provar compatibilidade com EF/prepared statements. [Self-hosted Docker](https://supabase.com/docs/guides/self-hosting/docker) · [Storage access control](https://supabase.com/docs/guides/storage/security/access-control) · [Novas chaves](https://supabase.com/docs/guides/getting-started/migrating-to-new-api-keys) · [Buckets](https://supabase.com/docs/guides/storage/buckets/fundamentals) · [Conexões PostgreSQL](https://supabase.com/docs/guides/database/connecting-to-postgres) · [Migrações EF Core](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)

**Alternativas**: MinIO isolado seria mais leve, mas não provaria compatibilidade com a API de Storage usada em produção; acesso direto do browser ao Supabase exigiria política e credenciais no cliente que contrariam a fronteira escolhida.

## 7. Integrações e consistência

**Decisão**: adaptadores servidores para Microsoft Graph/Outlook/Teams, IA e canais de notificação. Operações externas recebem identificador de correlação e chave de idempotência quando suportada. Estados transitam só após confirmação externa; falhas deixam pendência e registro de tentativa, com retry limitado para operações seguras. O processamento de reunião exige autorização registrada antes de enviar conteúdo à IA. A forma de obtenção do conteúdo de reunião exige validação técnica/operacional; o fluxo manual já previsto continua disponível.

**Alternativas**: marcar reunião concluída pelo horário ou pré-contrato aprovado por mera geração violaria a spec. Não incluir Clicksign na entrega inicial; contrato de integração só entra na evolução 2.

## 8. Núcleo de administração reutilizável

**Decisão**: `Justina.AdminCore` contém modelos de usuário, escopo, ações, concessões e casos de uso genéricos; recebe catálogo de módulos, política de autorização, repositório/Unit of Work e provedor de identidade por interfaces do hospedeiro. A API do Justina adapta essas interfaces com EF/PostgreSQL e políticas do produto. A UI administrativa recebe tokens de tema e componentes do host; teste de integração em host de referência prova uso sem dependência Justina/Supabase.

**Alternativas**: biblioteca que importa entidades Justina ou cliente Supabase não cumpre portabilidade; duplicar administração para cada produto traz divergência de segurança.

## Questões de negócio/implantação ainda abertas

- Escritório: escopo e registro da autorização da reunião, política de retenção definitiva, modelos/listas aprovados e participantes.
- TI: permissões Graph/Teams efetivamente disponíveis, domínio/TLS, backups e orçamento de capacidade do host.
- Segurança: aceitar janela técnica de 24 h para resumos offline; eventual política corporativa de dispositivos pode exigir desativar o opt-in para determinados perfis.

Nenhuma dessas respostas foi inventada como regra de negócio. Os caminhos de bloqueio e pendência da spec permanecem válidos.
