# Guia de execução e validação planejado — feature 001

**Estado**: contrato operacional para a fase de implementação. Os diretórios, imagens e comandos abaixo ainda serão criados em `tasks.md`/implementação; não são apresentados como já executáveis. O objetivo é permitir reproduzir a entrega inicial e seus testes inteiramente com Docker, sem recursos de produção. Consultar [plan.md](plan.md), [data-model.md](data-model.md) e [contracts/](contracts/) para escopo e respostas esperadas.

## Pré-requisitos

- Docker Engine/Compose recente, espaço suficiente para SDK .NET 11 RC2, PostgreSQL e stack Supabase local; navegador desktop e móvel/emulação para validação PWA. Versões de imagem e SDK devem estar fixadas por tag/digest e `global.json` quando a implementação começar.
- Integrações Microsoft 365 e IA em sandbox com credenciais de teste para cenários end-to-end que as exercitam; cenários determinísticos de falha usam adaptadores locais. O tenant de teste deve ter organizador com calendário/Teams, consentimento para permissões Graph de calendário e, para o cenário de ata automática, política e permissão próprias para transcrição. Nunca usar conta, bucket, banco ou chave de produção.
- `localhost` é permitido para teste de service worker; host remoto precisa HTTPS válido. Não colocar segredos em `appsettings` públicos, `wwwroot`, build args, manifesto ou repositório.

## Stack local prevista

`deploy/local/compose.yml` orquestrará `api`, `dashboard`, `partner`, `proxy`, `worker`, `migrate`, `tests`, `browser-tests` e um recorte versionado do Compose self-hosted oficial do Supabase (serviços `db`, `storage` e dependências/init exigidos pelo Storage). Não usar `supabase start` implicitamente: ele cria outra stack Docker com rede/portas próprias. Desenvolvimento e testes usam projetos Compose, redes, portas e volumes separados; teste não reutiliza bucket ou banco de desenvolvimento. O serviço `migrate` aplica migrações EF apenas ao schema Justina antes de liberar a API; `provision-storage` cria buckets privados e políticas no ambiente local, sem atribuir permissão pública. `tests` invoca a suíte xUnit completa contra PostgreSQL relacional e Supabase Storage real local; `browser-tests` usa o build PWA **publicado**, após primeira visita online, para os cenários de instalação/cache. Ambos propagam código de saída não zero.

Comandos alvo após implementação:

```bash
cp deploy/local/.env.example deploy/local/.env
docker compose -p justina-dev -f deploy/local/compose.yml up --build -d db storage proxy
docker compose -p justina-dev -f deploy/local/compose.yml run --rm migrate
docker compose -p justina-dev -f deploy/local/compose.yml run --rm provision-storage
docker compose -p justina-dev -f deploy/local/compose.yml up --build -d api worker dashboard partner
./deploy/local/test.sh
```

O Compose deve definir healthchecks, dependências, redes privadas e volumes por projeto. Caso a stack Supabase local use serviços adicionais, o arquivo Compose os documentará sem mudar o fluxo acima. O comando de teste completo futuro (`deploy/local/test.sh`) deve usar `justina-test` e `.env.test` não versionado, sem portas públicas conflitantes; executar **ambas** as suítes, aplicar migrações e provisionar buckets de teste em isolamento, falhar com código não zero e fazer limpeza determinística. CI chamará esse mesmo script em Docker. Testes PWA precisam cobrir instalação manual móvel, versão antiga do bundle e resposta da API que exige atualização.

## Cenários de validação inicial

| Cenário | Procedimento resumido | Resultado esperado |
| --- | --- | --- |
| Acesso e portabilidade | Criar parceiro/usuário, reduzir escopo, tentar link direto; criar nova versão de modelo aprovado, desativar o modelo e consultar documento anterior; configurar separadamente ações de IA e tentar chamada direta sem permissão; enviar comandos JSON e upload com token CSRF válido/ausente/inválido; rodar AdminCore e a mesma UI administrativa no host de referência com catálogo, persistência e tema próprios | 403/404 sem conteúdo indevido e sem chamada à IA; 400 antes de mutação sem CSRF válido; versão aprovada não é reescrita, modelo desativado não é selecionado e documentos anteriores mantêm versão exata; núcleo não depende de Justina/Supabase/tema; UI aplica tokens e componentes do outro host sem cópia ou alteração do núcleo; SC-005 |
| Lead e distribuição | Registrar lead válido/inválido, atribuir manualmente e ativar rodízio com/sem comercial ativo | Erros 400 por campo; fila/pendência e aviso coerentes; SC-001 |
| Agenda | Escolher opção via `getSchedule`, simular conflito, criar evento Outlook online Teams, repetir por timeout/chave idempotente e reagendar; conferir evento e caixas de teste de todos os participantes por até 5 minutos | Um evento com todos os participantes e convite/atualização recebido com horário e `onlineMeeting.joinUrl`; falha de entrega identificável; nenhum evento duplicado no retry; conflito 409 com alternativas; SC-002/003 |
| Ata e pré-contrato | No tenant de teste, produzir transcrição com permissão/política válidas; repetir sem transcrição, sem permissão da ação de IA, sem autorização de uso, com autorização revogada e sem política de papéis/artefatos derivados aprovada; revogar autorização/permissão após enfileirar e antes da execução do worker; conferir dados incertos e confirmar ata elegível sem comando separado de primeira geração; repetir confirmação, concorrer workers, testar modelo ausente/desativado, dado insuficiente, escolha ambígua e retomada; revogar permissão do pré-contrato após enfileirar e antes da IA | Link Teams sozinho não gera ata; autorização exige ator/papel, reunião, fonte, finalidade, evidência e estado auditáveis; sem artefato/autorização vigente/política aprovada/permissão de IA não há envio de conteúdo à IA, inclusive de intenção pendente, e ata manual permanece possível; confirmação e intenção são atômicas; sem avanço não há geração; bloqueio preserva ata confirmada; escolha/retomada conserva operação e só uma minuta; permissão e modelo são revalidados; pré-contrato `generated`, nunca aprovado; SC-004 |
| Arquivos e envio de lista | Gerar rascunho de lista aprovada, ajustar com revisão esperada, consultar como parceiro antes do envio, efetivar envio e repetir; simular revisão desatualizada e falha de notificação; enviar PDF para item publicado e consultar por parceiro autorizado e outro parceiro | Rascunho interno sem aviso e sem visibilidade ao parceiro; envio publica revisão e intenção única atomicamente; repetição não duplica aviso; conflito 409 não publica outra revisão; falha do aviso mantém lista enviada e identificável; objeto privado no Storage local e vínculo no PostgreSQL, sem acesso entre parceiros; recebido não significa suficiente; SC-005/006 |
| Retenção provisória | Avançar relógio sem política de retenção | Reunião/ata/PDF permanecem disponíveis a autorizados; SC-010 |
| PWAs | Publicar/instalar ambas, inspecionar `service-worker-assets.js` e Cache API, abrir deep link offline, navegar para auth/API offline, manter múltiplas abas durante update, interromper download, ativar/revogar opt-in, inspecionar payload do resumo após decifrar em teste isolado e simular quota/401/403/426 | `updateViaCache: 'none'`; shell só para rotas cliente; versão anterior continua se update falhar e nova aguarda fechamento das abas; ações online indisponíveis; resumos cifrados contêm somente alias/campos elegíveis, sem ID do atendimento no servidor mesmo após decifrar, e expiram/limpam; nenhum PDF/dado pessoal em cache; SC-011/012 |
| Acessibilidade das duas PWAs | Executar roteiros essenciais de administração e fila no dashboard, atendimento e envio de PDF na área parceira, e instalação, conexão e leitura offline autorizada em ambas; percorrer cada roteiro por teclado e leitor de tela em navegador desktop/móvel compatível | Controles e erros identificáveis, foco visível, etapa/estado/pendências expressos em texto, nenhuma armadilha de teclado e nenhuma ação disponível ao perfil bloqueada; registrar público, dispositivo, navegador, tecnologia assistiva e resultado por roteiro; SC-013 |

Cada combinação rota/verbo em [contracts/access.md](contracts/access.md) e [contracts/initial-api.md](contracts/initial-api.md) terá teste de integração de pipeline real, incluindo comandos com token CSRF válido, ausente e inválido. Cada regra nova terá teste unitário xUnit. Os testes de Storage incluem upload e recuperação de objeto privado no Supabase local, isolado de produção. Os cenários Graph em tenant de teste formam um gate de integração externa também executado pelo fluxo Docker com perfil e segredos de teste próprios; a suíte padrão usa adaptadores determinísticos e não exige tenant de produção.

## Protocolo dos pilotos de usabilidade

- **SC-001 — entrega inicial**: recrutar 20 duplas, cada uma com um cliente ou parceiro e um comercial, para respeitar os acessos distintos. A dupla recebe o mesmo roteiro de dados válidos e inicia com a interface aberta; sem ajuda, o primeiro registra o lead e o segundo localiza o atendimento na fila. Cronometrar do início da tarefa até a localização; sucesso exige fluxo correto em até 3 minutos. Aprovação: ao menos 18 de 20 sessões.
- **SC-006 — entrega inicial**: recrutar 10 comerciais e 10 parceiros com acesso aos mesmos atendimentos de teste adequados a cada papel. Sem orientação externa, cada participante deve identificar a etapa e os documentos pendentes; registrar ambas as respostas e o tempo, sem impor limite de tempo não previsto na spec. Aprovação: ao menos 9 de 10 em **cada** grupo, para que o resultado agregado não oculte falha de um público.
- **SC-009 — evolução 1**: recrutar 20 clientes participantes para sessão supervisionada com uma cópia de teste de parecer aprovado, sem habilitar sua apresentação ao cliente no produto antes da evolução 2. Sem ajuda, cada um localiza o problema analisado, o serviço proposto e as condições comerciais. Cronometrar do início da tarefa até as três respostas corretas; sucesso exige até 3 minutos. Aprovação: ao menos 18 de 20.

Registrar para cada participante um identificador não nominativo, público, versão da interface, dispositivo/navegador, início/fim, respostas, ajuda recebida e motivo de falha, sem copiar conteúdo jurídico para o relatório. Preservar o roteiro e a contagem de sucesso/falha por critério junto à evidência da entrega. Se não houver participantes suficientes ou representativos, registrar o critério como não verificado, sem declarar o gate aprovado.

## Configuração de implantação remota

`deploy/remote/compose.yml` executará imagens Docker imutáveis de `api`, `worker`, `dashboard`, `partner`, `proxy` e jobs `migrate`/`provision-storage` no host. **PostgreSQL e Storage ficam no projeto Supabase do ambiente**, fora do host; não subir PostgreSQL local nesse Compose. Registrar domínio/TLS de cada PWA, HTTPS no proxy e encaminhamento de `/api` de cada origem. O host usa rede privada para API/worker; somente o proxy expõe portas públicas. Fixar digest das imagens e fazer deploy por versão, mantendo rollback de imagem/asset compatível com migração.

Para cada ambiente `homolog` e `prod`, configurar separadamente: URL/credencial PostgreSQL de runtime, URL/credencial PostgreSQL **direta e separada para migração**, URL/secret key privada `sb_secret_...` do Storage (ou chave legada somente quando a stack fixada exigir), bucket privado de documentos e de artefatos, chaves de sessão/CSRF/push, Microsoft Graph/Teams, IA, domínio e origem permitida, parâmetros de upload e observabilidade. Validar conectividade IPv6 ou add-on IPv4 para a conexão direta de migração antes do deploy; runtime pode usar session pooler quando necessário, sem assumir transaction pooler compatível com EF. Preferir segredos injetados no runtime pelo host/secret manager; não copiar `.env` de produção ao repositório. Banco de teste tem projeto e credenciais próprios. Provisionar buckets/políticas e migrar somente o schema Justina **no ambiente alvo** antes de iniciar a nova API; registrar versão aplicada. Checar políticas default deny, backups e restauração de banco e Storage. Nunca compartilhar chave privada com PWA nem usar bucket público para PDFs.

Fluxo alvo no host após preparar segredos e imagens:

```bash
docker compose -f deploy/remote/compose.yml run --rm migrate
docker compose -f deploy/remote/compose.yml run --rm provision-storage
docker compose -f deploy/remote/compose.yml up -d api worker dashboard partner proxy
```

Antes de liberar tráfego, verificar healthchecks, origem/cookies das duas PWAs, instalação HTTPS, cache `no-store` da API/documentos, aplicação de políticas no bucket e acesso por parceiro. Exercitar integração com projeto Supabase de homologação isolado; validar que falha Microsoft/IA deixa pendência e não produz confirmação falsa. Evoluções 1–3 não são critério de liberação da entrega inicial.
