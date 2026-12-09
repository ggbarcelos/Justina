# Guia de execução e validação planejado — feature 001

**Estado**: contrato operacional para a fase de implementação. Os diretórios, imagens e comandos abaixo ainda serão criados em `tasks.md`/implementação; não são apresentados como já executáveis. O objetivo é permitir reproduzir a entrega inicial e seus testes inteiramente com Docker, sem recursos de produção. Consultar [plan.md](plan.md), [data-model.md](data-model.md) e [contracts/](contracts/) para escopo e respostas esperadas.

## Reuniões sugeridas pelo parceiro

Um administrador encaminha o pedido ao comercial interno participante. O Justina
envia a ele um e-mail com as opções e enfileira push para suas inscrições ativas.
Somente o comercial encaminhado vê esse pedido na própria fila e escolhe uma opção
futura no painel; ele cola o link HTTPS que criou no Teams. O Justina valida e salva
o horário, o fuso e esse link; não cria reunião nem evento em calendário. O worker
envia um convite iCalendar por SMTP ao contato do parceiro, ao cliente e ao
comercial. Todos os e-mails da Justina, inclusive os códigos de acesso, usam
`controladoria@advgoulart.com.br` definido em `MAIL_FROM`; o iCalendar usa o mesmo
endereço como organizador.

Validação automatizada: os testes usam PostgreSQL descartável, SMTP capturado e
credenciais simuladas. Eles conferem link HTTPS obrigatório, persistência, escolha
concorrente, e-mail de encaminhamento, push para inscrição ativa, remetente global
e conteúdo iCalendar dos três convites. Não há gate Graph para criar o link das
reuniões sugeridas pelo parceiro. Testes de agenda genérica e transcrição usam
seus próprios gates Microsoft 365. Não usar destinatários nem contas de produção.
Sem o gate SMTP real, não declarar o envio para caixas externas como verificado.

## Pré-requisitos

- Docker Engine/Compose recente, SDK .NET 11.0.100, PostgreSQL e stack Supabase local; navegador desktop e móvel/emulação para validação PWA. Versões de imagem e SDK ficam fixadas por tag e `global.json`.
- Microsoft 365 e IA em sandbox somente para cenários que chamam essas integrações; transcrição exige política e permissão próprias. Nunca usar conta, bucket, banco ou chave de produção. SMTP de teste é capturado no Mailpit; chaves VAPID de teste são próprias de cada origem. Gates externos não usam identidades, destinatários, chaves ou dados de produção.
- `localhost` é permitido para teste de service worker; host remoto precisa HTTPS válido. Não colocar segredos em `appsettings` públicos, `wwwroot`, build args, manifesto ou repositório.

## Stack local prevista

`deploy/local/compose.yml` orquestrará `api`, `dashboard`, `partner`, `proxy`, `worker`, `migrate`, `bootstrap-admin`, `mailpit`, `tests`, `browser-tests` e um recorte versionado do Compose self-hosted oficial do Supabase (serviços `db`, `storage` e dependências/init exigidos pelo Storage). Não usar `supabase start` implicitamente: ele cria outra stack Docker com rede/portas próprias. Desenvolvimento e testes usam projetos Compose, redes, portas e volumes separados; teste não reutiliza bucket ou banco de desenvolvimento. O serviço `migrate` aplica migrações EF apenas ao schema Justina antes de liberar a API; `provision-storage` cria buckets privados e políticas no ambiente local, sem atribuir permissão pública. `tests` invoca a suíte xUnit completa contra PostgreSQL relacional e Supabase Storage real local; `browser-tests` usa o build PWA **publicado**, após primeira visita online, para os cenários de instalação/cache. Ambos propagam código de saída não zero. Mailpit e seu armazenamento pertencem ao projeto isolado de dev/test; worker e API acessam key ring protegido e persistente do mesmo ambiente.

Comandos alvo após implementação:

```bash
cp deploy/local/.env.example deploy/local/.env
docker compose -p justina-dev -f deploy/local/compose.yml up --build -d db storage mailpit proxy
docker compose -p justina-dev -f deploy/local/compose.yml run --rm migrate
docker compose -p justina-dev -f deploy/local/compose.yml run --rm provision-storage
docker compose -p justina-dev -f deploy/local/compose.yml up --build -d api worker dashboard partner
./deploy/local/test.sh
```

O Compose deve definir healthchecks, dependências, redes privadas e volumes por projeto. Caso a stack Supabase local use serviços adicionais, o arquivo Compose os documentará sem mudar o fluxo acima. O comando de teste completo futuro (`deploy/local/test.sh`) deve usar `justina-test` e `.env.test` não versionado, sem portas públicas conflitantes; executar **ambas** as suítes, aplicar migrações e provisionar buckets de teste em isolamento, falhar com código não zero e fazer limpeza determinística. CI chamará esse mesmo script em Docker. Testes PWA precisam cobrir instalação manual móvel, versão antiga do bundle e resposta da API que exige atualização.

## Cenários de validação inicial

Na área interna, um administrador pode abrir **Equipe interna** (`/administration/users`) para convidar uma pessoa, consultar seu estado, editar nome, atribuir ou remover os perfis Jurídico e Comercial, bloquear/desbloquear uma conta ativa ou reenviar um convite pendente. O convite depende do worker e SMTP do ambiente; somente o consumo do link ativa uma conta convidada. Alterações efetivas de perfil e bloqueio revogam sessões existentes. Para testar, use apenas contas e caixa de e-mail do ambiente isolado; acesso com conta interna sem papel de administrador deve ser recusado. Este roteiro não declara o incremento pronto para teste do usuário nem substitui os gates de US1.

| Cenário | Procedimento resumido | Resultado esperado |
| --- | --- | --- |
| Acesso e portabilidade | Criar parceiro/usuário, reduzir escopo, tentar link direto; criar nova versão de modelo aprovado, desativar o modelo e consultar documento anterior; configurar separadamente ações de IA e tentar chamada direta sem permissão; enviar comandos JSON e upload com token CSRF válido/ausente/inválido; rodar AdminCore e a mesma UI administrativa no host de referência com catálogo, persistência e tema próprios | 403/404 sem conteúdo indevido e sem chamada à IA; 400 antes de mutação sem CSRF válido; versão aprovada não é reescrita, modelo desativado não é selecionado e documentos anteriores mantêm versão exata; núcleo não depende de Justina/Supabase/tema; UI aplica tokens e componentes do outro host sem cópia ou alteração do núcleo; SC-005 |
| Lead e distribuição | Parceiro registra lead; equipe interna cadastra em nome de parceiro; tentar omitir parceiro ou usar outro vínculo; atribuir manualmente e ativar rodízio com/sem comercial ativo | 400 por ausência de parceiro sem atendimento parcial; 403/404 fora de escopo; vínculo obrigatório e autoria preservados, fila/aviso coerentes; SC-001 |
| Convites de reunião | Encaminhar pedido a comercial com inscrição push ativa e e-mail; escolher sugestão futura; verificar SMTP e conteúdo `.ics` para parceiro, cliente e comercial | Push enfileirado, e-mail de encaminhamento enfileirado, reunião Teams criada sem escrita de calendário e três convites com mesmo horário/fuso/link; falha Graph não confirma; opção passada não gera convites; SC-002/003 |
| Ata e pré-contrato | No tenant de teste, produzir transcrição com permissão/política válidas; repetir sem transcrição, sem permissão da ação de IA, sem autorização de uso, com autorização revogada e sem política de papéis/artefatos derivados aprovada; revogar autorização/permissão após enfileirar e antes da execução do worker; conferir dados incertos e confirmar ata elegível sem comando separado de primeira geração; repetir confirmação, concorrer workers, testar modelo ausente/desativado, dado insuficiente, escolha ambígua e retomada; revogar permissão do pré-contrato após enfileirar e antes da IA | Link Teams sozinho não gera ata; autorização exige ator/papel, reunião, fonte, finalidade, evidência e estado auditáveis; sem artefato/autorização vigente/política aprovada/permissão de IA não há envio de conteúdo à IA, inclusive de intenção pendente, e ata manual permanece possível; confirmação e intenção são atômicas; sem avanço não há geração; bloqueio preserva ata confirmada; escolha/retomada conserva operação e só uma minuta; permissão e modelo são revalidados; pré-contrato `generated`, nunca aprovado; SC-004 |
| Arquivos e envio de lista | Gerar rascunho de lista aprovada, ajustar com revisão esperada, consultar como parceiro antes do envio, efetivar envio e repetir; simular revisão desatualizada e falha de notificação; enviar PDF para item publicado e consultar por parceiro autorizado e outro parceiro | Rascunho interno sem aviso e sem visibilidade ao parceiro; envio publica revisão e intenção única atomicamente; repetição não duplica aviso; conflito 409 não publica outra revisão; falha do aviso mantém lista enviada e identificável; objeto privado no Storage local e vínculo no PostgreSQL, sem acesso entre parceiros; recebido não significa suficiente; SC-005/006 |
| Retenção provisória | Avançar relógio sem política de retenção | Reunião/ata/PDF permanecem disponíveis a autorizados; SC-010 |
| PWAs | Publicar/instalar ambas, inspecionar `service-worker-assets.js` e Cache API, abrir deep link offline, navegar para auth/API offline, manter múltiplas abas durante update, interromper download, ativar/revogar opt-in, inspecionar payload do resumo após decifrar em teste isolado e simular quota/401/403/426 | `updateViaCache: 'none'`; shell só para rotas da PWA; versão anterior continua se update falhar e nova aguarda fechamento das abas; ações online indisponíveis; resumos cifrados contêm somente alias/campos elegíveis, sem ID do atendimento no servidor mesmo após decifrar, e expiram/limpam; nenhum PDF/dado pessoal em cache; SC-011/012 |
| Acessibilidade das duas PWAs | Executar roteiros essenciais de administração e fila no dashboard, atendimento e envio de PDF na área parceira, e instalação, conexão e leitura offline autorizada em ambas; percorrer cada roteiro por teclado e leitor de tela em navegador desktop/móvel compatível | Controles e erros identificáveis, foco visível, etapa/estado/pendências expressos em texto, nenhuma armadilha de teclado e nenhuma ação disponível ao perfil bloqueada; registrar público, dispositivo, navegador, tecnologia assistiva e resultado por roteiro; SC-013 |

Cada combinação rota/verbo em [contracts/access.md](contracts/access.md), [contracts/initial-api.md](contracts/initial-api.md), [contracts/scheduling.md](contracts/scheduling.md), [contracts/notifications.md](contracts/notifications.md) e [contracts/pwa.md](contracts/pwa.md) terá teste de integração de pipeline real, incluindo comandos com token CSRF válido, ausente e inválido. Cada regra nova terá teste unitário xUnit. Os testes de Storage incluem upload e recuperação de objeto privado no Supabase local, isolado de produção. Os cenários Graph em tenant de teste formam um gate de integração externa também executado pelo fluxo Docker com perfil e segredos de teste próprios; a suíte padrão usa adaptadores determinísticos e não exige tenant de produção.

## Protocolo dos pilotos de usabilidade

- **SC-001 — entrega inicial**: recrutar 20 duplas, cada uma com um parceiro comercial e um comercial interno, para respeitar os acessos distintos. A dupla recebe o mesmo roteiro de dados válidos e inicia com a interface aberta; sem ajuda, o primeiro registra o lead e o segundo localiza o atendimento na fila. Cronometrar do início da tarefa até a localização; sucesso exige fluxo correto em até 3 minutos. Aprovação: ao menos 18 de 20 sessões.
- **SC-006 — entrega inicial**: recrutar 10 comerciais e 10 parceiros com acesso aos mesmos atendimentos de teste adequados a cada papel. Sem orientação externa, cada participante deve identificar a etapa e os documentos pendentes; registrar ambas as respostas e o tempo, sem impor limite de tempo não previsto na spec. Aprovação: ao menos 9 de 10 em **cada** grupo, para que o resultado agregado não oculte falha de um público.
- **SC-014 — entrega inicial**: antes de iniciar, definir e registrar a quantidade de sessões e os perfis administrativos participantes. Cada participante cadastra um parceiro pessoa jurídica e dois contatos com nível de acesso atribuído. Cronometrar da abertura do formulário de cadastro do parceiro até salvar parceiro e contatos; sucesso exige concluir corretamente em até 8 minutos. Aprovação: ao menos 90% das sessões. Verificar separadamente, em todos os testes de segurança previstos, autenticação válida por código, recusa de código expirado/consumido/substituído e isolamento entre parceiros; esses testes não entram no denominador de usabilidade.
- **SC-015 — entrega inicial**: antes de iniciar, definir e registrar a quantidade de sessões e os perfis internos participantes. Cada participante configura ou edita o nível, os recursos e os menus de um contato. Cronometrar desde a exibição do formulário de edição até salvar; sem ajuda externa, sucesso exige concluir corretamente em até 2 minutos. Aprovação: ao menos 90% das sessões. Separadamente, todos os testes de segurança devem confirmar que a prévia corresponde às permissões efetivas, os menus refletem a configuração salva e links diretos recusam ações não autorizadas.
- **SC-009 — evolução 1**: recrutar 20 clientes participantes para sessão supervisionada com uma cópia de teste de parecer aprovado, fora da Justina e sem conceder login ou acesso temporário ao cliente final. Sem ajuda, cada um localiza o problema analisado, o serviço proposto e as condições comerciais. Cronometrar do início da tarefa até as três respostas corretas; sucesso exige até 3 minutos. Aprovação: ao menos 18 de 20.

Registrar para cada participante um identificador não nominativo, papel, versão da interface, dispositivo/navegador, início/fim, respostas, ajuda recebida e motivo de falha, sem copiar conteúdo jurídico para o relatório. Em SC-014/SC-015, conservar a definição prévia da amostra e dos perfis, além do numerador, denominador e percentual por critério. Preservar o roteiro e a contagem de sucesso/falha por critério junto à evidência da entrega. Se a amostra, o protocolo ou os resultados forem insuficientes ou incompletos, registrar o critério como não verificado, sem declarar o gate aprovado.

## Configuração de implantação remota

`deploy/remote/compose.yml` executará imagens Docker imutáveis de `api`, `worker`, `dashboard`, `partner`, `proxy` e jobs `migrate`/`provision-storage` no host. **PostgreSQL e Storage ficam no projeto Supabase do ambiente**, fora do host; não subir PostgreSQL local nesse Compose. Registrar domínio/TLS de cada PWA, HTTPS no proxy e encaminhamento de `/api` de cada origem. O host usa rede privada para API/worker; somente o proxy expõe portas públicas. Fixar digest das imagens e fazer deploy por versão, mantendo rollback de imagem/asset compatível com migração.

Para cada ambiente `homolog` e `prod`, configurar separadamente: URL/credencial PostgreSQL de runtime, URL/credencial PostgreSQL **direta e separada para migração**, URL/secret key privada `sb_secret_...` do Storage (ou chave legada somente quando a stack fixada exigir), bucket privado de documentos e de artefatos, key ring persistente/protegido de Data Protection, chaves VAPID por origem, SMTP com TLS/remetente/credenciais, parâmetros de sessão/ativação/recuperação, Microsoft Graph/Teams, IA, domínio e origem permitida, parâmetros de upload e observabilidade. Validar conectividade IPv6 ou add-on IPv4 para a conexão direta de migração antes do deploy; runtime pode usar session pooler quando necessário, sem assumir transaction pooler compatível com EF. Preferir segredos injetados no runtime pelo host/secret manager; não copiar `.env` de produção ao repositório. Banco de teste tem projeto e credenciais próprios. Provisionar buckets/políticas e migrar somente o schema Justina **no ambiente alvo** antes de iniciar a nova API; registrar versão aplicada. Checar políticas default deny, backups e restauração de banco e Storage. Nunca compartilhar chave privada com PWA nem usar bucket público para PDFs.

Fluxo alvo no host após preparar segredos e imagens:

```bash
docker compose -f deploy/remote/compose.yml run --rm migrate
docker compose -f deploy/remote/compose.yml run --rm provision-storage
docker compose -f deploy/remote/compose.yml up -d api worker dashboard partner proxy
```

Antes de liberar tráfego, verificar healthchecks, origem/cookies das duas PWAs, instalação HTTPS, cache `no-store` da API/documentos, aplicação de políticas no bucket e acesso por parceiro. Exercitar integração com projeto Supabase de homologação isolado; validar que falha Microsoft/IA deixa pendência e não produz confirmação falsa. Evoluções 1–3 não são critério de liberação da entrega inicial.

## Identidade e bootstrap na instalação nova

Depois de aplicar migrações em ambiente novo, executar uma única vez `docker compose -p justina-dev -f deploy/local/compose.yml run --rm bootstrap-admin`, com e-mail inicial em configuração secreta do ambiente. O job persiste marca única e envia ativação interna; não imprime senha/token nem concede outro administrador em execuções repetidas. Se o primeiro convite expirar antes da ativação, o modo explícito de reenvio valida a marca de bootstrap e só reemite para a mesma identidade interna, sem outra conta/papel. API e worker devem estar saudáveis para processar e-mail e ativação. No ambiente remoto, usar o job equivalente com segredos próprios, nunca Mailpit.

Mailpit usa SMTP 1025 e UI/API 8025 dentro da stack de teste. Recuperar no coletor o convite inicial interno; GET não consome, POST com CSRF define senha uma única vez. Validar login por senha somente na origem interna, senha correta/incorreta, ativação expirada/reutilizada, bloqueio, recuperação/reset sem enumeração e público incorreto. Para parceiros, cadastrar uma pessoa física e uma jurídica com múltiplos contatos; em um mesmo fluxo atribuir nível reutilizável, ajustar recursos/ações/menus e conferir prévia antes de ativar. Testar que escopo acima do parceiro é recusado, contato sem grants não ativa, alteração de nível não reescreve snapshots antigos e menu visível não concede ação.

No portal parceiro, pedir código para e-mail conhecido e desconhecido/inativo: todos recebem a mesma resposta inicial, mas somente contato e parceiro ativos com acesso completo recebem e-mail. Abrir o link da mensagem, que mostra diretamente a etapa de código com o e-mail registrado preenchido, digitar o código e confirmar a sessão. Repetir o acesso usando novo código; testar código errado, expirado após dez minutos, consumido, substituído e tentativas simultâneas/excedidas. A reemissão não zera a contagem de falhas; limites por e-mail e IP devem atuar. Nenhum código aparece em URL, log, telemetria ou armazenamento local. Cliente final não tem formulário de registro nem recebe acesso a atendimento.

Validar ticket de 8 h sem sliding, expiração, revogação na chamada seguinte após bloqueio/redução de escopo, replay de cookie após logout e reinício com key ring persistido. Alterar acesso de um contato não altera outros contatos. Com SMTP indisponível, falha é rastreável e envelope cifrado pode ser repetido até expiração; nenhum token ou código aparece em logs ou outbox em claro. Essa autenticação parceira por e-mail é fluxo de conveniência e não declara nível de garantia NIST.

## Gate das notificações

Nas duas origens, após login, ativar push por gesto explícito; verificar cadastro, renovação, consulta de metadados e remoção da inscrição com CSRF. Simular negação e ausência de suporte, 201/404/410/429/timeout/5xx e revogação de acesso antes do envio. 201 do serviço deve aparecer como accepted, nunca prova de entrega; falha conserva a pendência. Testar logout online/offline, troca de conta sem transferir inscrição e clique com sessão expirada/recurso alheio.

Na suíte Docker padrão, usar transporte push/Graph determinístico injetado em teste, mantendo PostgreSQL, Supabase e SMTP locais reais; testar a política de saída de produção com respostas DNS/HTTP controladas, inclusive IP privado, redirect e rebinding. Não habilitar bypass de SSRF em produção. Teste externo usa inscrições/tenant de homologação e configuração separada. Se gate externo não foi executado, registrar como não verificado.

Gate manual em iPhone/iPad físico com PWA na Tela de Início e sistema compatível: permissão por gesto, mensagem em segundo plano/app fechado, clique reautorizado, negação/revogação e logout. Registrar também versões reais de Chrome/Edge/Firefox/Safari desktop e Chrome Android homologadas. Automação Playwright/WebKit cobre interação, mas não substitui entrega nativa no aparelho.

## Prontidão para implementação

### Evidência parcial — 2026-10-23, 20:37 BRT

Na branch `feature/gestao-atendimento-juridico`, o endpoint de resumos offline agora delega a `GetOfflineSummariesHandler` com injeção explícita, corrigindo a falha de inicialização do host sem configuração de banco. Foram corrigidos também o import de `PublicAudience` e os nomes locais do teste de bootstrap. O build atual foi verificado com `rtk dotnet build tests/Justina.Api.IntegrationTests/Justina.Api.IntegrationTests.csproj --configuration Release --no-restore --disable-build-servers -m:1 /p:UseSharedCompilation=false`, fora das restrições de NamedPipe do sandbox: 3 projetos, 0 erros, 3 avisos NU1900/xUnit1051.

O runner xUnit v3 in-process executou as classes `WebPushTransportTests`, `OfflineSummaryEndpointsTests` e `BootstrapAdminTests` do assembly recém-compilado: 42 casos, 39 aprovados, 3 ignorados, 0 falhas, exit 0. WebPush teve 30 aprovados e 1 skip VAPID/AppleCrypto no macOS; resumo offline teve 9 aprovados e 1 skip relacional; bootstrap teve 1 skip relacional. Os skips PostgreSQL decorrem da ausência de `JUSTINA_TEST_POSTGRES` no ambiente desta rodada; não comprovam campos/alias/TTL/revogação persistidos nem concorrência do bootstrap. Revisões independentes do transporte WebPush e da correção de endpoint não encontraram achados acionáveis.

O daemon Colima respondeu fora do sandbox. Entretanto, `rtk bash deploy/local/test.sh` não avançou além dos anúncios de build por cerca de três minutos; o build isolado da API com `DOCKER_BUILDKIT=0`/`--progress plain` também não expôs etapa por mais de 60 segundos. Ambos foram interrompidos (130). Buildx não foi encontrado; a causa exata continua indeterminada. Leituras posteriores confirmaram ausência de contêineres, volumes e redes de `justina-test`. Nenhuma suíte Docker foi executada nesta rodada; limpeza após inicialização real, Linux VAPID, Graph e push físico permanecem **NOT RUN — UNVERIFIED**. T005/T062/T103/T115 seguem In Progress. Este registro não declara incremento pronto para teste do usuário nem aceite da feature.

Estes comandos e testes continuam alvos de implementação, não provas já executadas. A reconciliação em `tasks.md` retirou as quatro tarefas de acesso do cliente final, preservou seus IDs/issues como canceladas e detalhou identidade em T098–T105, agenda em T106–T111, push em T112–T119 e homologação de usabilidade de SC-014/SC-015 em T120. Parceiro obrigatório e autoria distinta estão em T026/T028/T029; T079/T084 registram resposta externa por usuário autorizado. T092 habilita avisos antes do aceite integrado de US2–US5, sem depender de sua conclusão. A Sprint 01 e seus itens permanecem preservados; complementos novos ficam no backlog e exigem replanejar capacidade antes do compromisso. Repetir a análise de consistência antes da implementação e registrar os gates executados, mantendo os demais como não verificados.

### Acesso por código ou senha e níveis administrativos (2026-12-09)

Após aplicar as migrações no ambiente local e iniciar API, worker e Mailpit, entre no Dashboard com uma conta interna já ativada. Escolha **Por código**, solicite o envio e digite o código do Mailpit. Saia e valide também **Por senha**. O Partner oferece os mesmos métodos. Na opção de senha da conta, preencha a nova senha e a confirmação, além da senha atual se já houver uma. Após salvar, entre novamente.

No Dashboard, entre com o administrador inicial e abra **Equipe interna**. Convide uma pessoa com nível **Administrador** ou **Superadmin**. Use **Gerenciar** para editar o nível de uma pessoa já cadastrada. Confira com um administrador comum que as opções de nível estão ocultas e que a API rejeita atribuições administrativas feitas por esse perfil.
