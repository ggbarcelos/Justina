# Especificação funcional: Gestão do atendimento comercial e jurídico

> **Mudança de produto em 2026-11-26** — O cadastro com contrato bancário obrigatório e o diagnóstico aprovado substituem o agendamento no CRM. A [especificação do novo fluxo](../002-diagnostico-contrato-bancario/spec.md) governa esse recorte. As regras anteriores de reunião e os cenários que dependem dela estão preservados abaixo para orientar a transição.

**Feature Branch**: `feature/gestao-atendimento-juridico`

**Created**: 2026-10-20

**Status**: Rascunho atualizado para validação e planejamento
**Input**: Descrição funcional do Justina e refinamentos de 2026-10-21 sobre cadastro PF/PJ, contatos de acesso, permissões individuais e autenticação por código temporário de e-mail, além de reunião, ata, parecer e contratação.

## Alteração solicitada em 2026-12-09 — acesso e administração

A equipe interna poderá entrar no Dashboard com código recebido por e-mail ou com senha. Parceiros também poderão escolher código ou senha. Após entrar, cada usuário poderá criar ou trocar sua senha, confirmando a nova senha; a sessão iniciada por senha durará mais que a iniciada por código. Estas decisões substituem as restrições anteriores que reservavam código ao parceiro e senha à equipe interna.

O administrador inicial existente será o primeiro superadmin. Somente superadmins poderão criar ou alterar a atribuição dos níveis de administrador e superadmin. O Dashboard oferecerá a gestão desses acessos.

## Clarifications

### Session 2026-10-20

- Q: Como o Justina deve agir quando não houver autorização registrada para usar o conteúdo da reunião na geração da ata? → A: Exigir autorização registrada no Justina; sem ela, bloquear a ata automática e permitir ata manual.
- Decisão sobre acesso temporário do cliente substituída pela sessão de 2026-10-21: o cliente final não acessa a Justina.
- Q: Como a lista de documentos deve ser definida antes de ser enviada ao parceiro? → A: Usar lista aprovada por serviço, com ajustes registrados por usuário autorizado.
- Q: Na entrega inicial, como o comercial responsável por um novo lead deve ser definido? → A: Começar com atribuição manual e permitir ao administrador ativar o rodízio automático entre comerciais ativos.
- Q: A entrega inicial pode entrar em produção antes de o escritório definir os prazos de guarda e exclusão do conteúdo das reuniões, atas e documentos? → A: Sim; manter esses dados até o escritório definir a política de retenção.

### Session 2026-10-21

- Q: Além dos parceiros comerciais, a equipe interna do escritório — administrador, comercial e jurídico — continuará tendo acesso à Justina? → A: Sim. Equipe interna e parceiros comerciais terão acesso conforme suas permissões; o cliente final não terá login, cadastro autônomo nem acesso temporário à Justina.
- Q: Todo atendimento deve estar vinculado a um parceiro comercial desde o cadastro, inclusive quando a equipe interna fizer o registro? → A: Sim. O parceiro comercial é obrigatório desde o cadastro; a equipe interna pode cadastrar em nome dele, preservando a autoria do usuário que registrou o atendimento.
- Q: Como representar parceiros comerciais pessoas físicas e jurídicas e as pessoas que acessam em nome deles? → A: Manter um cadastro de parceiro com tipo pessoa física ou jurídica e os dados de identificação correspondentes; cadastrar um ou mais contatos nominados, cada um com e-mail e acesso individual. Para pessoa física, usar nome completo e CPF; para pessoa jurídica, razão social e CNPJ.
- Q: Como os contatos de parceiros devem autenticar-se sem que a equipe interna administre senhas? → A: Usar autenticação por código enviado ao e-mail já cadastrado, válido por dez minutos e sem senha. O e-mail inclui um link para a página de acesso; a pessoa informa o código nessa página para iniciar a sessão.
- Q: Como configurar o acesso dos contatos de cada parceiro? → A: A equipe interna deve atribuir a cada contato um nível de acesso reutilizável, ajustar os recursos e menus daquele contato dentro do limite do parceiro e concluir tudo num fluxo simples. A visibilidade do menu não substitui a permissão para executar a ação.

### Session 2026-10-22

- Q: Quais perfis e ações devem ser autorizados para leads e documentos? → A: Administradores e advogados internos, além de parceiros, podem enviar documentos, cadastrar e consultar leads e enviar e ler PDFs. Para parceiros, a autorização permanece limitada aos atendimentos do próprio parceiro e às concessões configuradas; ações não descritas por “e afins” não são concedidas por inferência.

### Session 2026-11-09 — decisões substituídas em 2026-11-21

- Q: Quem participa de uma reunião solicitada pelo parceiro e como essa pessoa se relaciona com o responsável do lead? → A: A equipe interna escolhe um comercial interno ativo para participar daquela reunião. Essa escolha não altera o responsável do lead no CRM.
- Q: Como verificar as sugestões do parceiro e proceder quando a agenda do comercial não está conectada? → A: Para cada opção, conferir um intervalo de 60 minutos na agenda Outlook do participante. Opções ocupadas não podem ser aceitas; se nenhuma estiver livre, solicitar novas opções ao parceiro. Sem conexão de agenda, o participante escolhido recebe a solicitação para combinar o horário externamente; depois desse acordo, um usuário autorizado pode registrar a opção com confirmação manual explícita.

### Session 2026-11-20 — decisão de conexão substituída em 2026-11-21

- Q: O parceiro precisa conectar uma agenda para receber o convite? → A: Não. A resposta histórica exigia conexão Outlook do comercial interno para confirmar; essa conexão individual foi removida pela decisão de 2026-11-21. O parceiro e o cliente recebem convites por e-mail como participantes externos.
- Q: O que acontece se o comercial interno não tiver o Outlook conectado ou consentido para escrita? → A: Resposta histórica substituída em 2026-11-23: o comercial não conecta agenda; ele cria o link Teams e o Justina envia convites iCalendar por e-mail.

### Session 2026-11-21 — decisão substituída em 2026-11-23

- Q: O comercial precisa conectar sua agenda pessoal para receber um pedido de reunião? → A: Não. Ao encaminhar, o comercial escolhido recebe aviso push em suas inscrições ativas e e-mail com as opções do parceiro. Ele escolhe uma opção no Justina; o servidor cria uma reunião Teams independente de calendário e envia convite de calendário por e-mail ao contato do parceiro, ao cliente e ao comercial. Nenhuma agenda individual é conectada, consultada ou alterada neste fluxo.
- Q: Como a equipe interna recebe os avisos? → A: E-mail é sempre enfileirado ao encaminhar. Push é obrigatório para inscrições ativas do comercial escolhido e não pode ser desligado por preferência de evento; o usuário precisa ter autorizado push no navegador/dispositivo.

### Session 2026-11-23

- Q: Quem cria o link da reunião e qual remetente deve ser usado nos e-mails do Justina? → A: O comercial cria o link no Teams e o informa no Justina ao confirmar a opção. Um link HTTPS válido é obrigatório; o Justina não cria a reunião nem chama o Graph para obter link. Todos os e-mails enviados pelo Justina, inclusive códigos de acesso, avisos de encaminhamento e convites, usam `controladoria@advgoulart.com.br` como remetente (`MAIL_FROM`).

## User Scenarios & Testing *(mandatory)*

### Contexto e limites

O Justina acompanha o atendimento da entrada do lead à abertura do caso jurídico após a assinatura do contrato. Todo atendimento deve estar vinculado a um parceiro comercial desde o cadastro, inclusive quando a equipe interna o registra em nome desse parceiro. O parceiro pode ser pessoa física ou jurídica e mantém um ou mais contatos de acesso identificados individualmente por nome e e-mail; no caso de pessoa física, o próprio parceiro pode ser seu contato. A equipe interna cadastra e administra esses parceiros e contatos, atribuindo a cada contato seu nível de acesso e os recursos e menus disponíveis; cada contato autentica-se pelo e-mail previamente cadastrado e por código temporário, sem senha administrada pela equipe interna. Seus demais usuários são integrantes autorizados da equipe interna do escritório — administrador, comercial e jurídico — e parceiros comerciais. O comercial conduz a oportunidade e a reunião; o jurídico decide sobre parecer e contrato; o parceiro fornece documentos e acompanha os atendimentos aos quais tem acesso; o administrador governa acessos e parâmetros. O cliente final é a pessoa referenciada no atendimento e não é usuário da Justina: não tem login, cadastro autônomo, portal ou acesso temporário. Informações e decisões obtidas com ele fora da Justina são registradas por usuários autenticados e autorizados, com autoria, momento e vínculo ao atendimento. Participar de reunião no Teams ou assinar na Clicksign não concede acesso à Justina. A entrega inicial oferece uma experiência web instalável para usuários internos em computadores e uma área web dos parceiros adequada a dispositivos móveis, também instalável. O administrador usa a experiência interna.

As **quatro etapas do atendimento** descrevem a jornada de uma oportunidade. As **fases de entrega do produto** indicam quando cada capacidade será disponibilizada. Uma etapa não equivale a uma entrega. A etapa e o estado de cada atendimento devem aparecer em texto, com pendências e histórico; cores são apenas apoio visual.

| Etapa do atendimento | Marco de entrada | Resultado esperado | Entrega da capacidade |
| --- | --- | --- | --- |
| 1. Entrada e agendamento | Lead registrado | Responsável definido, horário confirmado e convite enviado | Inicial |
| 2. Reunião, ata e pré-contrato | Reunião por voz no Teams confirmada como realizada | Ata conferida, pendências identificadas, pré-contrato e lista documental gerados | Inicial |
| 3. Documentos e parecer | Documentos solicitados ou recebidos | Documentação conferida e parecer de apresentação comercial revisado e aprovado pelo jurídico | Recebimento e acompanhamento: inicial; análise e parecer: evolução 1 |
| 4. Aceite, contrato final e assinatura | Parecer aprovado para apresentação | Resposta do cliente, contrato completado e aprovado pelo jurídico, assinaturas concluídas e caso aberto | Contratação: evolução 2; execução: evolução 3 |

**Entrega inicial — núcleo operacional.** Inclui administração de parceiros, usuários, acessos e modelos de contrato; cadastro e distribuição de leads; fila comercial; pedido de reunião com horários sugeridos pelo parceiro; escolha interna de uma opção; reunião independente de calendário no Teams; envio de convites por e-mail; registro do conteúdo da reunião; ata com extração assistida e conferência humana; pré-contrato gerado com modelo aprovado; lista de documentos; envio e acompanhamento dos arquivos pelo parceiro; e visão do estado e das pendências. O pré-contrato termina no estado **gerado**, sem revisão ou aprovação jurídica. Documentos podem ser recebidos e acompanhados, sem análise de suficiência nesta entrega.

**Evolução 1 — análise jurídica.** Acrescenta verificação de suficiência, pedidos de complemento, extração de informações dos documentos em PDF, cruzamento com a ata, geração de parecer em modelo de apresentação comercial, revisão, ajustes e aprovação jurídica do parecer apresentável.

**Evolução 2 — contratação.** Acrescenta apresentação do parecer ao cliente, aceite ou recusa, negociação, complementação do pré-contrato após concordância do cliente, aprovação jurídica da versão final, envio à Clicksign para assinatura digital, acompanhamento de assinaturas e abertura do caso após todas as assinaturas exigidas.

**Evolução 3 — execução.** Acrescenta tarefas do serviço jurídico, comunicação a financeiro e controladoria, gestão de pendências da execução e indicadores. A prestação jurídica continua sob responsabilidade da equipe da Goulart.

**Experiências instaláveis na entrega inicial.** As duas experiências devem informar como instalar e atualizar o aplicativo, mostrar quando estiverem sem conexão e permitir reabrir a interface instalada. Operações que dependem de confirmação do servidor, Microsoft 365, IA ou envio de documentos exigem conexão. Cada usuário pode optar explicitamente por manter no dispositivo somente resumos mínimos de atendimentos autorizados; a opção pode ser revogada e não abrange conteúdo jurídico nem arquivos. As regras verificáveis estão em FR-044 a FR-050.

### User Story 1 — Administrar parceiros, contatos e acessos (Prioridade: P1; entrega inicial)

Como administrador, quero cadastrar parceiros como pessoas físicas ou jurídicas e associar contatos de acesso individuais, limitar suas permissões e gerir modelos de contrato, para que cada pessoa acesse apenas as informações e ações necessárias sem a equipe interna precisar administrar senhas dos parceiros.

**Por que P1**: Os demais fluxos dependem de acesso controlado e de modelos aprovados.

**Teste independente**: Cadastrar parceiro pessoa física ou jurídica, adicionar mais de um contato com e-mails próprios, definir para cada contato um nível de acesso e ajustar seus recursos e menus, autenticar um contato com código temporário, bloquear um contato, testar acesso normal e por link direto, criar nova versão de modelo aprovado e desativar o modelo preservando documentos anteriores.

**Cenários de aceite**:

1. **Dado** um parceiro pessoa física, **quando** o administrador o cadastra, **então** pode registrar nome completo, CPF, endereço e cidade sem exigir CNPJ, e pode associar o próprio parceiro como contato de acesso.
2. **Dado** um parceiro pessoa jurídica, **quando** o administrador o cadastra, **então** pode registrar razão social, CNPJ, endereço e cidade e associar vários contatos, cada um identificado por nome e e-mail próprios.
3. **Dado** um contato ativo e previamente cadastrado, **quando** ele informa seu e-mail para iniciar o primeiro acesso ou uma nova sessão, **então** recebe uma mensagem de acesso com link para a página de autenticação e código válido por dez minutos; ao informar o código válido, inicia sessão sem criar ou administrar senha.
4. **Dado** um código expirado, já utilizado ou substituído por um novo pedido, **quando** o contato tenta autenticar-se, **então** o código é recusado e não é iniciada uma sessão.
5. **Dado** um e-mail não cadastrado na área de parceiros, **quando** é solicitado um código, **então** a tela informa que o e-mail não foi encontrado. Contatos bloqueados e parceiros inativos não recebem código utilizável nem obtêm sessão.
6. **Dado** um parceiro ativo com vários contatos, **quando** a equipe interna cadastra ou edita cada contato, **então** atribui a cada um um nível de acesso reutilizável e pode ajustar individualmente os recursos e menus disponíveis, sempre dentro do escopo máximo do parceiro.
7. **Dado** um usuário do parceiro, **quando** tenta acessar por link direto um módulo, ação, atendimento ou documento não autorizado, **então** o acesso é negado e nenhum conteúdo sensível é exibido.
8. **Dado** um usuário bloqueado ou um parceiro com escopo reduzido, **quando** tenta continuar a operação, **então** o bloqueio ou a redução de escopo se aplica ao acesso aos dados e às ações.
9. **Dado** um modelo de contrato ou de parecer aprovado, **quando** o administrador altera seu conteúdo ou aplicabilidade, **então** uma nova versão é criada sem modificar a versão aprovada; os documentos anteriores continuam vinculados à versão exata que utilizaram.
10. **Dada** uma ação de inteligência artificial cadastrada, **quando** o administrador altera os perfis autorizados, **então** a concessão fica limitada ao escopo aplicável e a chamada direta à ação por perfil não autorizado é recusada sem executar a integração.
11. **Dado** um host de referência com catálogo, persistência e identidade visual próprios, **quando** a administração reutilizável é integrada, **então** a mesma interface administrativa usa os tokens e componentes desse host sem alterar o núcleo ou copiar a interface.
12. **Dado** um modelo utilizado em documentos anteriores, **quando** o administrador o desativa, **então** ele deixa de ser elegível para novas seleções e os documentos e versões anteriores permanecem identificáveis e consultáveis por usuários autorizados.
13. **Dado** o acesso de um contato, **quando** a equipe interna define ou altera seu nível, recursos ou menus no mesmo fluxo de cadastro ou edição, **então** uma visão resumida mostra o acesso resultante antes de salvar, e a alteração não modifica as permissões dos demais contatos.

### User Story 2 — Registrar e distribuir o lead (Prioridade: P1; entrega inicial)

Como parceiro comercial autenticado ou usuário interno autorizado, quero registrar o motivo e os contatos do atendimento; como comercial, quero receber a oportunidade na fila, para iniciar o acompanhamento sem perder dados ou documentos já enviados.

**Por que P1**: Cria a unidade de trabalho de todas as etapas.

**Teste independente**: Registrar lead vinculado a parceiro comercial, inclusive por usuário interno em nome dele; recusar cadastro sem parceiro, atribuir um comercial e localizar a solicitação com autoria, vínculo, estado e arquivos iniciais.

**Cenários de aceite**:

1. **Dados** nome, contato, e-mail e motivo válidos e um parceiro comercial identificado, **quando** parceiro comercial autenticado ou usuário interno autorizado registra o lead, **então** uma solicitação identificável é criada, já vinculada ao parceiro, e aparece na fila comercial. No cadastro feito pelo parceiro, a temperatura inicial (`cold`, `warm` ou `hot`) é obrigatória; a equipe interna recebe o valor escolhido e pode atualizá-lo conforme sua autorização.
2. **Dada** uma solicitação sem responsável no modo manual, **quando** entra na fila, **então** permanece pendente até atribuição por usuário interno autorizado; após a definição, o comercial responsável é avisado.
3. **Dado** um arquivo enviado no início do atendimento, **quando** usuário autorizado consulta a solicitação, **então** o arquivo aparece vinculado a ela e pode ser classificado posteriormente.
4. **Dado** um cliente final sem perfil de parceiro comercial ou integrante da equipe interna, **quando** tenta cadastrar um lead ou acessar um atendimento diretamente, **então** a Justina não oferece cadastro autônomo, login ou acesso temporário a ele; os dados são registrados por usuário autenticado e autorizado.
5. **Dado** o rodízio automático ativado pelo administrador, **quando** um novo lead válido entra na fila, **então** recebe um comercial ativo pelo rodízio e esse responsável é avisado; sem comercial ativo, permanece pendente de atribuição.
6. **Dado** um cadastro sem parceiro comercial identificado, **quando** alguém tenta registrar o lead, **então** a criação é recusada com indicação do vínculo obrigatório, sem solicitação parcial.
7. **Dado** usuário interno autorizado cadastrando em nome de um parceiro comercial, **quando** conclui o registro, **então** o atendimento nasce vinculado a esse parceiro e mantém a autoria do usuário interno; um usuário de parceiro não pode usar esse fluxo para cadastrar em nome de outro parceiro fora de seu escopo.
8. **Dado** um lead que está sendo registrado, **quando** o parceiro ou usuário interno escolhe como ele chegou, **então** a origem de captação fica registrada separadamente do público que efetuou o cadastro e pode ser consultada na fila autorizada.
9. **Dado** um lead que está sendo registrado, **quando** o parceiro ou usuário interno informa pessoa física ou jurídica, **então** deve informar CPF válido para pessoa física ou CNPJ válido e razão social para pessoa jurídica; o nome e os contatos identificam a pessoa de contato/representante. Os dados são persistidos normalizados e apresentados completos somente na área interna.
10. **Dado** um atendimento acompanhado por um comercial atribuído, **quando** o comercial classifica sua temperatura e define uma próxima ação com data, **então** a alteração é salva com revisão concorrente e aparece no histórico interno; parceiro não recebe o conteúdo da próxima ação nem seus eventos de histórico.
11. **Dado** uma temperatura de lead, **quando** a equipe interna autorizada a define ou atualiza, **então** pode escolher não classificado, frio (sem retorno ou decisão futura), morno (conversa em andamento) ou quente (interesse confirmado e próximo passo em prazo próximo); a temperatura escolhida pelo parceiro no cadastro permanece preenchida até uma atualização autorizada e não altera etapa nem estado de atribuição.
12. **Dado** um lead do próprio parceiro sem pedido de reunião, **quando** o parceiro altera seus dados de contato ou exclui o cadastro, **então** a mudança é registrada com revisão e autoria; leads excluídos deixam de aparecer nas filas sem apagar o histórico.
13. **Dado** um lead ainda ativo do próprio parceiro e um contato parceiro autenticado, **quando** ele pede uma reunião indicando uma ou mais opções futuras de data/horário com fuso válido, ou completa um pedido legado marcado para receber opções, **então** o pedido registra o contato solicitante a partir da sessão, mantém separados os dados de nome/e-mail do cliente final, bloqueia edição/exclusão pelo parceiro e aparece na caixa comercial com as opções sugeridas. A interface começa com três opções, permite ajustar a quantidade de uma a doze e exige ao menos uma opção válida.
14. **Dado** um pedido de reunião na caixa comercial, **quando** um administrador ou comercial elegível o encaminha, **então** escolhe um comercial interno ativo; o selecionado recebe e-mail com todas as opções e push em suas inscrições ativas. Ele escolhe uma opção persistida e futura, sem digitar horário livre, consulta ou conexão de agenda. A escolha é concorrente e auditada.
15. **Dado** uma opção escolhida pelo comercial, **quando** confirma o agendamento, **então** o Justina cria uma reunião Teams independente de calendário e enfileira convites por e-mail para contato solicitante do parceiro, cliente e comercial interno, com arquivo iCalendar, data, horário, fuso e link Teams. As telas conectadas são avisadas por SignalR e recarregam dados pelas APIs autorizadas; o parceiro recebe apenas avisos do próprio vínculo, sem payload de lead. Os comandos por botão permanecem disponíveis para toque e teclado.
16. **Dado** um pedido com zero opções, mais de doze opções, opções duplicadas, data passada ou fuso inválido, **quando** o parceiro tenta enviá-lo, **então** o servidor recusa o pedido sem persistência parcial e identifica a validação a corrigir.
17. **Dado** um contato parceiro autenticado que envia um pedido, **quando** um usuário interno consulta o Kanban, **então** a identidade e o e-mail exibidos como solicitante correspondem ao contato vinculado à sessão validada, mesmo se o cliente tentar enviar nome/e-mail de solicitante diferentes no corpo da requisição.
18. **Dado** um pedido antigo em `requested` ou `forwarded` sem opções persistidas, **quando** a nova migração é aplicada, **então** ele aparece no estado `needs_options` para o parceiro reenviar opções e continua visível à equipe interna até isso ocorrer; reuniões antigas em `scheduled` mantêm data, fuso e link existentes sem opções inventadas.
19. **Dado** um pedido encaminhado cujas opções não servem à equipe, **quando** o comercial solicita novas opções, **então** o pedido retorna a `needs_options`, as opções antigas deixam de ser selecionáveis e o parceiro pode reenviar alternativas; a mudança registra autor, momento e revisão, sem consultar a disponibilidade de uma agenda.
20. **Dado** um lead cadastrado pelo parceiro, **quando** aparece no Kanban interno, **então** o cartão exibe a temperatura inicial escolhida pelo parceiro e não exibe próxima ação comercial; usuários internos autorizados podem alterar a temperatura no atendimento.
21. **Dado** o Kanban do parceiro ou da equipe interna em uma tela menor que a largura somada das etapas, **quando** ele é exibido, **então** as colunas mantêm largura legível e podem ser percorridas por rolagem horizontal acessível por toque e teclado; cartões e opções de data/horário quebram o texto sem ocultar conteúdo ou controles.

### User Story 3 — Agendar e reagendar a reunião (Prioridade: P1; entrega inicial)

Como integrante autorizado da equipe interna, quero receber o pedido de reunião encaminhado, escolher uma das opções sugeridas pelo parceiro e enviar convites por e-mail aos participantes, para confirmar uma reunião Teams sem conectar ou escrever em agendas pessoais.

Na área parceira, o fluxo começa pelo cadastro do lead. Depois do cadastro, o parceiro solicita uma reunião vinculada ao lead e sugere opções. A equipe interna escolhe um comercial interno para participar, sem alterar o responsável do lead no CRM. O comercial recebe e-mail e push em uma inscrição ativa, entra no Justina, escolhe uma opção futura e informa o link HTTPS que criou no Teams. A confirmação salva esse link e envia e-mail com convite iCalendar aos três participantes: contato do parceiro, cliente e comercial. Nenhum usuário conecta a agenda; o Justina não cria reuniões no Teams, não consulta disponibilidade nem marca evento em calendário.

**Por que P1**: Viabiliza a passagem da entrada para a reunião.

**Teste independente**: Encaminhar ao comercial e validar e-mail/push; escolher opção, informar um link Teams HTTPS criado pelo comercial, confirmar e validar o link, o remetente e o convite iCalendar nos e-mails de todos os participantes.

**Cenários de aceite**:

1. **Dado** um pedido com opções do parceiro, **quando** a equipe interna o encaminha a um comercial ativo, **então** o Justina registra o participante separado do responsável do lead, envia e-mail com as opções e enfileira push obrigatório para as inscrições ativas desse comercial, sem exigir conexão ou disponibilidade de agenda.
2. **Dado** uma opção sugerida pelo parceiro que ainda está no futuro, **quando** o comercial a seleciona, cola um link HTTPS criado no Teams e confirma, **então** o Justina conserva a opção, o fuso e o link informado, sem criar reunião, consultar agenda ou criar evento de calendário.
3. **Dado** uma opção inválida, inexistente ou passada, **quando** o comercial tenta confirmá-la, **então** o Justina recusa a confirmação e não enfileira convites.
4. **Dado** um lead já atribuído, **quando** a equipe escolhe outro comercial para participar daquela reunião, **então** o participante da reunião é registrado separadamente e o responsável do lead permanece inalterado.
5. **Dada** a confirmação, **quando** os e-mails são aceitos pelo SMTP, **então** cada convite iCalendar contém data, horário, fuso, link Teams informado, todos os participantes e `controladoria@advgoulart.com.br` como organizador/remetente; o atendimento mostra a opção confirmada sem afirmar entrega SMTP final.
6. **Dado** um link ausente ou inválido ou uma falha na fila de persistência, **quando** o comercial confirma uma opção, **então** o atendimento não é apresentado como agendado nem convites são enfileirados; o erro permanece identificável por código seguro e correlação no log.
7. **Dada** uma pessoa sem sessão válida de parceiro comercial ou equipe interna, ou sem permissão sobre o atendimento, **quando** tenta escolher ou alterar um horário na Justina, **então** a ação é negada e nenhum dado do atendimento é exibido; não há acesso temporário do cliente final.

### User Story 4 — Conferir a ata e gerar o pré-contrato (Prioridade: P1; entrega inicial)

Como comercial, quero conferir a ata da reunião por voz no Teams e obter um pré-contrato a partir do modelo adequado, para registrar o relato do cliente e os termos discutidos e preparar a contratação sem tratar informações incertas como acordadas.

**Por que P1**: É o resultado central da primeira entrega.

**Teste independente**: Concluir uma reunião por voz no Teams, conferir a ata e seus campos, manter uma condição ambígua pendente e confirmar a ata para disparar a geração do pré-contrato a partir do modelo aprovado compatível; repetir a confirmação sem duplicar a minuta.

**Cenários de aceite**:

1. **Dada** uma reunião por voz no Teams confirmada como realizada e a autorização registrada para usar seu conteúdo, **quando** o conteúdo fica disponível no atendimento, **então** o Justina gera uma ata vinculada à reunião, acessível apenas a usuários autorizados, e o comercial pode conferir e corrigir as informações propostas.
2. **Dado** o relato do cliente e as condições discutidas, **quando** a ata é gerada ou registrada manualmente, **então** ela distingue histórico e problema narrados, serviço pretendido, escopo, entregas, valores e honorários, condições de pagamento, acordos e pendências, indicando a origem e o estado de confirmação de cada informação relevante.
3. **Dado** um dado ausente, ambíguo ou não confirmado, **quando** a ata ou os campos estruturados o apresentam, **então** ele permanece pendente e não aparece como acordo ou cláusula definitiva.
4. **Dados** o avanço para possível proposta, serviço e tipo de contrato confirmados e modelo aprovado compatível, **quando** o comercial confirma a ata, **então** o Justina dispara automaticamente a geração do pré-contrato, informa seu andamento, seleciona o modelo aplicável, identifica sua versão, aproveita apenas informações confirmadas, destaca lacunas e disponibiliza a minuta em estado **gerada** quando o processamento terminar, sem revisão ou aprovação jurídica.
5. **Dado** que não existe modelo aprovado compatível, faltam informações indispensáveis ou falta permissão para a ação de IA do pré-contrato, **quando** a ata é confirmada, **então** a confirmação da ata é preservada, a geração fica pendente com motivo visível e nenhum processamento não autorizado é realizado.
6. **Dada** uma reunião sem avanço para possível proposta, **quando** a ata é confirmada, **então** ela permanece registrada e nenhum pré-contrato é gerado.
7. **Dada** uma reunião sem autorização registrada para usar seu conteúdo, **quando** o comercial tenta gerar a ata automaticamente, **então** o processamento é bloqueado e ele pode registrar a ata manualmente.
8. **Dada** uma autorização de uso revogada, **quando** alguém tenta iniciar novo processamento automático do conteúdo daquela reunião, **então** o processamento é bloqueado e a pendência fica visível, sem impedir a ata manual.
9. **Dada** uma ata já confirmada, **quando** sua confirmação é repetida ou a geração já concluída é retomada, **então** o Justina conserva a mesma operação e a minuta existente, sem criar duplicata.
10. **Dados** vários modelos aprovados plausíveis, **quando** a escolha exige confirmação humana, **então** a ata permanece confirmada, a geração aguarda a escolha autorizada com motivo registrado e a retomada conclui a mesma operação.

### User Story 5 — Solicitar e acompanhar documentos (Prioridade: P1; entrega inicial)

Como parceiro comercial vinculado ao atendimento desde o cadastro, quero receber a lista de documentos necessários e enviar os arquivos solicitados; como comercial, quero ver o que chegou e o que falta, para preparar o atendimento para análise posterior.

**Por que P1**: Completa o núcleo operacional e preserva a entrada dos documentos.

**Teste independente**: Gerar rascunho de lista, ajustar e enviar sua revisão ao parceiro, repetir o envio sem duplicar aviso, enviar arquivo para um item e verificar recebido e pendente, sem declarar suficiência documental.

**Cenários de aceite**:

1. **Dados** serviço e informações conferidas e uma lista documental aprovada para esse serviço, **quando** a lista é gerada, **então** seus itens ficam vinculados ao atendimento como rascunho interno, sem publicação ao parceiro nem aviso; ajustes exigem usuário autorizado e registro da alteração.
2. **Dado** um item solicitado, **quando** o parceiro autorizado envia um PDF, **então** o arquivo fica vinculado ao atendimento e ao item, com autoria e data.
3. **Dada** uma lista parcialmente atendida, **quando** comercial ou parceiro autorizado abre o atendimento, **então** vê itens com arquivo recebido e itens pendentes, sem indicação automática de suficiência jurídica.
4. **Dado** um arquivo recebido, **quando** ele é classificado para um item da lista, **então** sua origem, vínculo e estado de conferência permanecem visíveis; o simples recebimento não autoriza usar seus dados no parecer.
5. **Dada** uma revisão de lista em rascunho, **quando** usuário interno autorizado efetiva seu envio, **então** essa revisão fica disponível ao parceiro vinculado, o envio registra autoria e momento e um aviso genérico é solicitado.
6. **Dada** uma lista já enviada, **quando** a mesma solicitação de envio é repetida, **então** a revisão publicada e a intenção de aviso permanecem únicas; uma edição ou envio concorrente com revisão desatualizada é recusado.
7. **Dada** uma lista publicada, **quando** o aviso ao parceiro falha, **então** a lista continua disponível na interface e a falha fica identificável para acompanhamento e nova tentativa.

### User Story 9 — Consultar resumos no aplicativo instalado (Prioridade: P1; entrega inicial)

Como usuário interno ou parceiro autorizado, quero instalar minha área e escolher se guardo resumos mínimos no meu dispositivo, para reconhecer o estado dos atendimentos durante uma falha de conexão sem expor documentos ou informações jurídicas.

**Por que P1**: A instalação, a continuidade de leitura e a proteção dos dados locais fazem parte das duas experiências da entrega inicial.

**Teste independente**: Instalar cada área, optar pelo armazenamento local, perder a conexão, consultar apenas resumos permitidos, revogar a opção e testar logout e redução de acesso.

**Cenários de aceite**:

1. **Dada** uma das áreas em navegador compatível e conexão segura, **quando** o usuário segue as instruções de instalação, **então** consegue abri-la como aplicativo e recebe aviso compreensível quando uma versão nova estiver pronta.
2. **Dado** que o usuário não optou por manter dados locais, **quando** a conexão cai, **então** apenas a interface e orientação sobre reconexão ficam disponíveis; dados de atendimentos não aparecem por armazenamento local involuntário.
3. **Dada** a opção explícita, **quando** a conexão cai dentro do prazo local, **então** a área pode mostrar somente identificador local não nominativo, etapa, estado resumido, quantidade de pendências e momento da última sincronização dos atendimentos antes autorizados, sinalizados como potencialmente desatualizados; nenhuma ação de negócio é confirmada offline.
4. **Dado** que o usuário revoga a opção, sai da conta, troca de conta ou o prazo local termina, **quando** a área é aberta, **então** os resumos locais não são apresentados e são apagados do dispositivo; a redução ou perda de permissão apaga os resumos afetados na próxima comunicação com o servidor.
5. **Dado** um dispositivo offline quando um acesso é revogado remotamente, **quando** a área permanece sem conexão, **então** o resumo expira no prazo local e a interface avisa que a autorização não pôde ser revalidada; ao reconectar, o conteúdo afetado é removido antes de nova exibição.
6. **Dado** um documento, ata, conteúdo de reunião, dado pessoal, minuta ou credencial, **quando** o aplicativo instalado opera ou atualiza, **então** esse conteúdo não é incluído no armazenamento local opcional nem fica disponível offline por armazenamento automático.
7. **Dada** qualquer uma das duas áreas, **quando** uma pessoa percorre seus fluxos essenciais por teclado e leitor de tela, **então** consegue identificar controles, erros, etapa e pendências e concluir as ações disponíveis ao seu perfil sem bloqueio de acessibilidade.

### User Story 6 — Analisar documentos e aprovar parecer (Prioridade: P2; evolução 1)

Como jurídico, quero conferir os documentos recebidos e revisar um parecer de apresentação comercial, para mostrar ao cliente uma proposta fundamentada no seu caso e em informações validadas.

**Por que P2**: Depende dos registros e arquivos da primeira entrega.

**Teste independente**: Receber PDFs com texto e com páginas em imagem, solicitar complemento quando necessário, conferir os dados extraídos e aprovar uma versão rastreável do parecer.

**Cenários de aceite**:

1. **Dada** documentação recebida, **quando** o jurídico a confere, **então** pode aprovar sua suficiência ou pedir complemento ao parceiro, mantendo o atendimento na etapa documental enquanto houver insuficiência.
2. **Dado** um PDF com texto ou páginas em imagem cujo recebimento foi conferido e liberado pelo jurídico para análise, **quando** seus dados são propostos, **então** o jurídico pode conferir as informações extraídas contra o documento de origem e corrigir ou rejeitar trechos não confiáveis.
3. **Dada** documentação suficiente e dados conferidos, **quando** o parecer é preparado, **então** ele usa um modelo de apresentação legível e adequado ao cliente, reúne contexto do problema, constatações, serviço, escopo, valores e honorários propostos, condições de pagamento e pendências antes da aprovação.
4. **Dada** uma versão revisada, **quando** o jurídico aprova o parecer, **então** a aprovação identifica versão e responsável; somente essa versão aprovada pode ser apresentada ao cliente.
5. **Dado** um perfil sem permissão para extração documental por IA, **quando** tenta solicitá-la por acesso direto, **então** a ação é recusada antes de enviar o PDF à integração, mesmo que o documento tenha sido liberado para análise.

### User Story 7 — Responder à proposta e assinar (Prioridade: P2; evolução 2)

Como usuário autorizado da equipe interna ou de parceiro comercial, quero registrar a resposta do cliente à proposta apresentada fora da Justina; como comercial e jurídico, queremos completar, aprovar e encaminhar o contrato final para assinatura, para abrir o caso apenas após a contratação completa.

**Por que P2**: Exige aprovação jurídica prévia.

**Teste independente**: Apresentar parecer aprovado, registrar recusa, ajuste ou concordância, completar o pré-contrato com os dados validados, aprovar a versão final e acompanhar as assinaturas exigidas.

**Cenários de aceite**:

1. **Dado** um parecer aprovado pelo jurídico e liberado para apresentação, **quando** usuário autorizado registra a resposta obtida com o cliente fora da Justina, **então** o registro identifica a versão mostrada, a resposta do cliente, a autoria e o momento do registro; o cliente não acessa a Justina.
2. **Dada** uma recusa, **quando** o motivo é registrado, **então** a oportunidade é encerrada sem envio para assinatura ou abertura de caso.
3. **Dado** pedido de ajuste no parecer ou nas condições, **quando** surge nova versão, **então** ela retorna à revisão e aprovação jurídica; se o escopo mudar, o atendimento retorna antes à análise documental e jurídica.
4. **Dada** a concordância do cliente com a proposta apresentada, **quando** o contrato é preparado, **então** o pré-contrato da reunião é complementado com dados documentais conferidos, serviço, escopo, valores e honorários acordados, condições e identificação das partes; lacunas permanecem visíveis.
5. **Dado** um contrato completo, **quando** o jurídico revisa e aprova sua versão final, **então** a aprovação identifica versão e responsável; alteração posterior exige nova revisão e aprovação.
6. **Dado** um contrato final completo e aprovado, **quando** ele é enviado à Clicksign, **então** cada assinatura exigida é acompanhada; o caso só é aberto após a confirmação de todas.
7. **Dada** uma pessoa sem sessão válida de parceiro comercial ou equipe interna, ou sem permissão sobre o atendimento e a versão apresentada, **quando** tenta registrar uma resposta na Justina, **então** a ação é negada; o cliente final não recebe acesso temporário para responder.

### User Story 8 — Iniciar e acompanhar o serviço (Prioridade: P3; evolução 3)

Como equipe da Goulart, quero iniciar tarefas do serviço e comunicar financeiro e controladoria após a contratação, para acompanhar execução e pendências.

**Por que P3**: Depende do caso aberto na evolução 2.

**Teste independente**: Confirmar assinaturas, abrir caso, arquivar contrato, criar tarefas iniciais e registrar avisos.

**Cenários de aceite**:

1. **Dado** um contrato com todas as assinaturas exigidas confirmadas, **quando** o caso é aberto, **então** o contrato assinado fica arquivado, tarefas iniciais são criadas e financeiro e controladoria são informados.
2. **Dado** um caso aberto, **quando** a equipe atualiza etapa ou pendência, **então** o acompanhamento mostra o estado e permite apurar indicadores sem substituir a prestação jurídica humana.

### Edge Cases

- Lead sem campo obrigatório: impedir criação e indicar o que corrigir, sem gerar solicitação parcial.
- Lead sem parceiro comercial identificado, inclusive no cadastro pela equipe interna: impedir criação e indicar o vínculo obrigatório; o usuário interno registra em nome do parceiro e conserva sua própria autoria. Um parceiro não pode indicar outro fora de seu escopo.
- Cadastro de parceiro pessoa física: registrar nome completo e CPF, permitir endereço e associar a própria pessoa como contato; não exigir razão social ou CNPJ.
- Cadastro de parceiro pessoa jurídica: registrar razão social e CNPJ e permitir vários contatos com nome e e-mail separados; bloquear ou remover um contato não desativa os demais contatos nem o parceiro.
- Contato sem nível de acesso atribuído: não ativar seu acesso até a equipe interna escolher um nível e confirmar seus recursos e menus; a equipe deve poder configurar isso no mesmo fluxo de cadastro ou edição.
- Redução do escopo do parceiro: impedir que qualquer contato mantenha acesso a recursos ou ações que excedam o novo limite e atualizar seus menus disponíveis.
- Tentativa de autenticação com e-mail não cadastrado: informar que o e-mail não foi encontrado. Para parceiro/contato inativo, não emitir código utilizável nem conceder sessão.
- Código de acesso inválido, expirado após dez minutos, já consumido ou substituído por novo pedido: negar a autenticação e permitir solicitar outro código.
- Falha ou atraso na entrega do e-mail de acesso: não iniciar sessão sem código válido; permitir que o contato solicite novo código sem a equipe interna definir ou recuperar uma senha.
- Endereço de e-mail de contato do parceiro e e-mail do cliente final: manter seus papéis distintos; registrar e-mail do cliente no atendimento não cria conta ou acesso à Justina.
- Cliente final tenta cadastrar lead, consultar atendimento, escolher horário ou responder à proposta diretamente na Justina: não oferecer jornada pública, login ou acesso temporário; exigir registro por parceiro comercial ou integrante da equipe interna autenticado e autorizado. Participação no Teams e assinatura na Clicksign são interações externas, sem login na Justina.
- Nenhum comercial interno elegível ou nenhuma opção proposta adequada: manter solicitação na fila ou devolver ao parceiro para enviar alternativas, sem confirmar horário fictício nem consultar agenda individual.
- Rodízio ativado sem comercial ativo disponível: manter o lead na fila sem responsável e exibir pendência para atribuição manual.
- Na API genérica de agenda (`contracts/scheduling.md`), horário ocupado entre consulta e confirmação deve ser recusado; falha ao criar ou atualizar evento não pode mostrar a reunião como confirmada ou reagendada. Essas verificações não se aplicam às reuniões confirmadas a partir das sugestões do parceiro.
- Pedido de reunião com menos de uma ou mais de doze opções, opções iguais no mesmo instante, data/horário passado ou fuso inválido: recusar sem salvar pedido incompleto e indicar correção; a interface inicia com três opções e só permite remover até restar uma.
- Solicitante tenta enviar ou alterar o nome/e-mail do contato parceiro no navegador: ignorar os campos enviados e obter nome/e-mail do contato da sessão validada; conservar o nome/e-mail do cliente final como dados distintos do lead.
- Contato solicitante é bloqueado ou tem nome/e-mail alterado depois do pedido: preservar o snapshot usado no pedido e sua autoria para o Kanban e o histórico, sem conceder acesso ao contato bloqueado.
- Pedido legado em `requested`/`forwarded` sem opções na migração: mostrar `needs_options` ao parceiro e à equipe interna; permitir reenviar opções com a revisão atual e preservar o histórico anterior. Pedido legado `scheduled`: preservar data, fuso/link já registrados e não sintetizar uma opção sugerida.
- Nenhuma das opções encaminhadas serve à equipe, ou todas vencem antes da escolha: permitir ao comercial solicitar alternativas; retirar as opções antigas da seleção e devolver o pedido ao parceiro em `needs_options` sem marcar reunião como agendada. Esse fluxo não consulta disponibilidade de agenda.
- Na API genérica de agenda (`contracts/scheduling.md`), participante adicionado após agendamento deve ser incluído no evento e comunicado; convite antigo não deve ser o único registro visível após reagendamento. Reuniões sugeridas pelo parceiro são confirmadas uma vez e usam convites por e-mail.
- Data da reunião alcançada sem comprovação de realização: manter estado pendente de confirmação; a passagem do tempo não conclui a reunião.
- Conteúdo da reunião ausente, incompleto ou não vinculável: exibir pendência, não inventar dados e não gerar ata ou pré-contrato como se a reunião estivesse documentada. Correções do comercial preservam valor anterior e autoria.
- Autorização para uso do conteúdo da reunião ausente: impedir geração automática da ata; permitir que o comercial registre a ata manualmente, com autoria e histórico.
- Valor, honorários, escopo ou condição de pagamento não discutidos ou conflitantes: registrar como pendência; não preencher como acordo nem afirmar que o pré-contrato está completo.
- Reunião sem indicação de avanço para proposta: guardar a ata e não gerar pré-contrato; se o avanço for confirmado posteriormente, aplicar os mesmos critérios de modelo e de dados conferidos.
- Mais de um modelo de contrato aparentemente compatível: exigir confirmação da escolha por usuário autorizado antes de gerar a minuta; registrar o modelo escolhido e o motivo da confirmação.
- Modelo não aprovado ou incompatível: impedir o pré-contrato e explicar a pendência. Termos indefinidos nunca aparecem como acordados.
- Lista documental aprovada ausente para o serviço: impedir o envio de lista improvisada ao parceiro e mostrar pendência até aprovação da lista aplicável.
- Lista documental em rascunho: permitir ajuste interno auditado antes do envio; não publicar ao parceiro nem emitir aviso. Envio repetido preserva a mesma revisão e intenção de aviso; falha de notificação não reverte a publicação.
- Arquivo enviado antes da lista ou sem item: preservá-lo no atendimento para classificação autorizada, sem considerar item atendido automaticamente.
- Arquivo em formato não aceito para a lista documental: informar o parceiro e manter o item pendente até o envio de um PDF válido.
- PDF ilegível, página em imagem sem dados confiáveis ou informação extraída divergente da ata: exibir trecho e origem para conferência, manter dado pendente e permitir pedido de arquivo legível ou complemento.
- Cliente concorda com o parecer, mas contrato ainda tem lacunas ou não recebeu aprovação jurídica: manter a negociação sem envio para assinatura.
- Parecer ou contrato alterado depois da aprovação: registrar nova versão e exigir nova aprovação antes de apresentação ou assinatura, conforme o documento afetado.
- Falha de push ou mensagem privada: manter tarefa ou pendência na interface e registrar falha de entrega.
- Política de retenção ainda não definida: manter conteúdo de reuniões, atas e documentos sob os controles de acesso existentes, sem exclusão automática baseada em prazo, até o escritório definir a política.
- Aplicativo instalado sem conexão, atualização interrompida ou armazenamento indisponível: conservar a interface utilizável para orientação, indicar ausência de atualização e impedir confirmação fictícia de ações; dados locais opcionais podem desaparecer quando o dispositivo liberar espaço.
- Logout, troca de conta, revogação de opção local ou permissão: limpar resumos locais conforme FR-048; sem reconexão, a revogação remota só pode ser aplicada após a janela local expirar ou a conexão voltar.
- Parceiro desvinculado, usuário bloqueado ou acesso por link direto: negar visualização e ações sobre conteúdo sem permissão.
- Nas evoluções: documento contraditório, mudança de escopo, versão substituída, recusa ou assinatura faltante preservam os bloqueios e retornos das respectivas jornadas.

## Requirements *(mandatory)*

### Functional Requirements

**Acesso, administração e rastreabilidade — entrega inicial**

- **FR-001**: O administrador deve cadastrar parceiros comerciais e usuários individuais da equipe interna ou desses parceiros, atualizar seus dados e ativar ou bloquear seus acessos. Administradores atribuem e removem explicitamente os perfis internos `lawyer` e `commercial`; somente administradores podem conceder ou remover `lawyer`. Cada contato de parceiro deve receber um nível de acesso e suas permissões individuais antes de ser ativado. O cliente final não é usuário da Justina e não deve ter login, cadastro autônomo ou acesso temporário.
- **FR-002**: O administrador deve definir, por parceiro, o escopo máximo de módulos, recursos e ações disponíveis. Para cada contato, deve atribuir um nível de acesso e poder ajustar individualmente os recursos e menus visíveis dentro desse escopo; as permissões do contato não podem exceder o limite do parceiro.
- **FR-003**: O Justina deve aplicar autorização às ações e aos dados, inclusive por link direto. A visibilidade de um item de menu deve orientar a navegação, mas não conceder permissão; ocultar um menu não pode ser o único bloqueio de acesso.
- **FR-004**: Cada parceiro deve consultar apenas atendimentos e documentos aos quais esteja vinculado; acesso interno deve respeitar responsabilidades e permissões.
- **FR-005**: O administrador deve definir perfis autorizados separadamente para cada ação de inteligência artificial, incluindo geração de ata, proposta/seleção de modelo para pré-contrato e extração de dados documentais quando essa evolução estiver disponível. A autorização deve ser revalidada no caso de uso e imediatamente antes da execução externa quando houver trabalho pendente; acesso direto à rota por perfil não autorizado deve ser recusado sem processar conteúdo.
- **FR-006**: Conteúdo da reunião, atas, documentos, pareceres e contratos devem ser exibidos apenas a perfis autorizados em todas as experiências do produto.
- **FR-007**: Alterações relevantes de dados da reunião, ata, documentos, dados extraídos, minutas, pareceres, estados, aprovações e recusas devem registrar autoria, data, estado e versão aplicável, preservando versões anteriores.
- **FR-008**: O administrador deve cadastrar, aprovar, atualizar e desativar modelos de contrato e de parecer, identificando suas versões e os serviços e tipos de documento aos quais se aplicam. Mudança de conteúdo ou aplicabilidade de versão aprovada exige nova versão, preservando a anterior. Desativar um modelo impede novas seleções e preserva as versões e os documentos já vinculados.

**Entrada e agendamento — etapa 1, entrega inicial**

- **FR-009**: Parceiro comercial autenticado ou integrante autorizado da equipe interna deve poder registrar lead com nome da pessoa de contato/representante, contato, e-mail, motivo do cliente final, tipo obrigatório (`pessoa física` ou `pessoa jurídica`), CPF válido para pessoa física ou CNPJ válido e razão social para pessoa jurídica, origem de captação opcional (`indicação`, `WhatsApp`, `site`, `redes sociais`, `evento`, `outro` ou `não informado`) e vínculo obrigatório com parceiro comercial desde o cadastro. A identificação fiscal é normalizada e validada na entrada; a área interna pode consultar o valor completo e a área do parceiro deve exibi-lo mascarado. A equipe interna pode cadastrar em nome desse parceiro, mantendo identificada a autoria do usuário que efetuou o registro; usuários de parceiro só podem cadastrar dentro do próprio escopo autorizado. O Justina deve validar os dados e o vínculo antes de criar solicitação; sem parceiro identificado, deve recusar a criação e indicar o campo a corrigir, sem solicitação parcial. A origem de captação é distinta da origem técnica do registro (`internal` ou `partner`). A validação dos dados de contato não concede acesso ao cliente final nem exige emissão ou resgate de acesso temporário para ele.
- **FR-010**: Cada lead válido deve originar solicitação identificável na fila comercial, obrigatoriamente vinculada ao parceiro comercial desde o cadastro, com autoria do registro, estado, pendências, origem e documentos já recebidos.
- **FR-057**: O parceiro pode editar os dados de contato do próprio lead ou excluí-lo enquanto ativo e antes de solicitar reunião. A exclusão é lógica, mantém eventos e autoria, e remove o lead das consultas ativas. Alteração e exclusão exigem revisão esperada; depois de solicitar reunião, ambas são recusadas.
- **FR-058**: O contato de parceiro autenticado pode solicitar uma reunião uma única vez para um lead ativo do próprio parceiro, informando de uma a doze opções futuras de data/horário e respectivos fusos válidos; a interface deve iniciar com três opções e permitir adicionar ou remover opções enquanto restar ao menos uma. O servidor deriva a identidade do contato e seu e-mail da sessão validada, sem aceitar esses campos do cliente, e registra-os separados do nome/e-mail do cliente final. O pedido e as opções ficam persistidos com data, autoria e evento de histórico, bloqueiam edição/exclusão do lead pelo parceiro e aparecem na caixa comercial. Como compatibilidade da migração, apenas pedidos legados sem opções podem receber novo envio pelo mesmo contato autorizado.
- **FR-059**: Somente administradores encaminham o pedido e escolhem um usuário interno ativo com perfil comercial para participar daquela reunião. O participante fica persistido separadamente do responsável do lead (`AssignedToUserId`), que não pode ser alterado por esse fluxo. O comercial escolhido recebe e-mail com as opções e push obrigatório para suas inscrições ativas, sem consulta de agenda; sua fila exibe somente reuniões encaminhadas a ele. Somente esse participante pode confirmar uma opção. Administradores podem reatribuir a reunião ou solicitar novas opções, mas não confirmá-la em nome do participante. Se nenhuma opção servir, o comercial encaminhado pode devolver o pedido ao parceiro para sugerir novos horários. A escolha deve usar revisão esperada e uma opção persistida; cada transição registra autor, momento e revisão.
- **FR-060**: O CRM interno deve permitir somente as transições válidas: administrador move `requested` para `forwarded`; comercial encaminhado move `forwarded` para `scheduled` ao selecionar uma opção; administrador ou comercial encaminhado move `forwarded` para `needs_options` ao solicitar novas alternativas. A área parceira permite mover um lead novo para `requested` e completar um pedido `needs_options`; a equipe interna vê esse estado até o reenvio. Pedidos antigos `requested`/`forwarded` sem opções entram em `needs_options`, e pedidos antigos `scheduled` preservam horário/fuso/link sem gerar sugestões retroativas. As transições chamam operações autorizadas do servidor, preservam revisão e autoria e não aceitam mudança de etapa ou seleção de opção apenas no cliente. Opções inválidas, duplicadas, passadas ou fora do limite são recusadas sem solicitação parcial.
- **FR-061**: Após lead criado, reunião solicitada, encaminhada, devolvida para novas opções ou agendada, o Justina deve publicar um aviso genérico por SignalR ao CRM interno autorizado e ao Kanban conectado do parceiro vinculado para recarregar dados pelas respectivas APIs autorizadas. A conexão do parceiro pertence a um grupo isolado por parceiro e não recebe payload de lead; a falta de conexão SignalR não desfaz a transição. O Justina deve enfileirar Web Push durável para inscrições ativas do comercial escolhido quando encaminha uma reunião, independentemente da preferência opcional; os demais avisos push continuam sujeitos a inscrição e preferência. A falta de inscrição ativa ou a falha do push não desfaz a transição, e o e-mail de encaminhamento é mantido.
- **FR-062**: Os Kanbans do parceiro e da equipe interna devem preservar a largura legível de cada etapa e oferecer rolagem horizontal acessível quando as colunas não couberem na tela. Nomes, e-mails, instruções e opções de reunião devem quebrar linha sem cortar texto; o seletor de data e horário deve se ajustar à largura e à altura da tela e manter seus controles visíveis.
- **FR-063**: Todo e-mail enviado pela Justina deve usar `controladoria@advgoulart.com.br` como remetente, inclusive código de acesso de parceiro, ativação/recuperação de conta interna, avisos de reunião e convites. A configuração global `MAIL_FROM` deve conter esse endereço para API e worker; nenhuma fatia de e-mail pode definir outro remetente.
- **FR-011**: Na entrega inicial, somente administradores podem configurar a política de atribuição e atribuir manualmente um lead a um comercial elegível. O administrador pode ativar o rodízio automático entre usuários internos ativos que tenham o perfil explícito `commercial`; usuários bloqueados ou sem esse perfil não são elegíveis. Sem comercial ativo elegível, a solicitação deve permanecer pendente de atribuição manual. Em qualquer modo, após a definição do responsável, o Justina deve avisá-lo.
- **FR-056**: O parceiro deve escolher uma temperatura inicial `cold`, `warm` ou `hot` ao cadastrar um lead; o atendimento e o Kanban interno recebem esse valor. Administradores e o comercial atribuído podem atualizá-lo para `unclassified`, `cold`, `warm` ou `hot` com a revisão atual e registrar as mudanças no histórico. A equipe interna também pode registrar uma próxima ação estruturada (`contact`, `schedule_meeting`, `request_documents` ou `follow_up`) e data/hora no detalhe interno; o cartão do Kanban não deve exibir esses campos. Alterações devem registrar autor, momento, revisão e valores anteriores/novos sem guardar conteúdo livre. Parceiros podem consultar a temperatura e origem de captação nos seus atendimentos autorizados, mas não recebem a próxima ação interna nem os eventos correspondentes. `temperature` não é etapa nem estado de atribuição; a ausência de classificação é explícita e não é inferida automaticamente.
- **FR-012**: Para solicitações com opções de horário enviadas pelo parceiro, o Justina deve permitir que a equipe interna escolha um comercial interno ativo para participar daquela reunião e notificar o comercial por e-mail e push em suas inscrições ativas, sem alterar o responsável do lead. O comercial pode solicitar novas opções ao parceiro.
- **FR-013**: Usuário autenticado e autorizado sobre o atendimento deve poder escolher uma opção futura persistida pelo parceiro. O Justina não consulta disponibilidade de agenda e recusa opção ausente, inválida ou passada. O registro identifica seu autor; não há confirmação por acesso temporário do cliente final.
- **FR-014**: Após o comercial encaminhado escolher uma opção futura e fornecer um link HTTPS válido da reunião Teams que criou, o Justina deve persistir o horário, o fuso e o link sem criar reunião no Teams, consultar ou escrever em calendário; deve enfileirar um convite iCalendar com esses dados para o contato solicitante do parceiro, o cliente e os participantes internos cadastrados. O convite usa `controladoria@advgoulart.com.br` como organizador. O parceiro e o cliente não precisam ter conta Microsoft ou conectar agenda à Justina. Se o link ou os e-mails dos participantes necessários estiverem ausentes ou inválidos, a confirmação é recusada.
- **FR-015**: Na API genérica de agenda descrita separadamente em `contracts/scheduling.md`, ao reagendar, o Justina deve atualizar o evento e avisar participantes sobre novo horário e link quando mudar, preservando histórico. Esse fluxo não é usado por reuniões confirmadas a partir das sugestões do parceiro; nele, a escolha é final e os convites são enviados por e-mail.
- **FR-016**: Ausência de resposta deve permanecer visível e pode originar lembretes conforme parâmetros operacionais; a data marcada, sozinha, não deve concluir a reunião.

**Reunião, ata, pré-contrato e documentos — etapas 2 e início da 3, entrega inicial**

- **FR-017**: O comercial deve poder registrar se a reunião ocorreu e manter pendência quando não houver confirmação.
- **FR-018**: Após a reunião por voz no Teams, o Justina deve associar seu conteúdo ao atendimento e gerar uma ata automaticamente somente se houver autorização vigente registrada para essa reunião, fonte de conteúdo e finalidade de geração automática. O registro deve identificar o ator e seu papel verificado, a origem da evidência, o momento e o estado da autorização. Somente papel habilitado por política aprovada pelo escritório pode registrar ou revogar a autorização; revogação impede novos processamentos automáticos, inclusive os que estavam pendentes e ainda não enviaram conteúdo à IA. Sem autorização vigente, deve bloquear o processamento automático e permitir que o comercial registre a ata manualmente. A ata deve ser consultável apenas por usuários autorizados. O escritório ainda deve definir quais papéis podem autorizar e o tratamento dos artefatos já derivados após revogação, antes de habilitar a geração automática.
- **FR-019**: A ata deve registrar o relato do cliente sobre seu problema, objetivo, fatos relevantes, decisões e acordos da reunião, bem como as informações necessárias a uma possível proposta: serviço pretendido, escopo e entregas, valores e honorários discutidos, condições de pagamento, partes envolvidas e pendências. Cada informação relevante deve distinguir proposta, confirmação e origem no conteúdo autorizado da reunião ou no registro manual atribuído ao comercial.
- **FR-020**: O comercial deve poder conferir, corrigir e confirmar a ata e seus campos estruturados; informação ausente, ambígua ou não confirmada deve permanecer pendente, com alterações rastreáveis.
- **FR-021**: O Justina não deve apresentar conteúdo proposto por inteligência artificial como fato confirmado, condição acordada, cláusula aprovada ou decisão jurídica sem confirmação humana correspondente.
- **FR-022**: A confirmação da ata deve disparar automaticamente a geração do pré-contrato quando houver avanço para possível proposta, com andamento e pendências visíveis. A geração exige serviço e tipo de contrato confirmados, permissão própria da ação de IA e modelo contratual ativo, aprovado e compatível, proposto por inteligência artificial e selecionado automaticamente com a versão utilizada registrada. A seleção deve seguir uma matriz de compatibilidade aprovada pelo negócio, que identifique os dados usados na escolha e o resultado quando nenhum ou vários modelos forem compatíveis. Se houver mais de um modelo plausível, a escolha exige confirmação de usuário autorizado; sem modelo compatível ou informação suficiente para escolhê-lo, deve impedir geração e indicar pendência. Falta de dados, modelo, escolha ou permissão mantém a geração pendente sem desfazer a confirmação válida da ata e sem processamento não autorizado. Repetir a confirmação ou retomar a mesma geração não deve duplicar a operação nem a minuta. Sem avanço para proposta, deve preservar a ata sem solicitar geração de pré-contrato.
- **FR-023**: O pré-contrato deve aproveitar apenas dados confirmados da ata, identificar termos indefinidos e ter estado **gerado**; esse estado não significa **revisado**, **aprovado**, **completo** ou **assinado**, nem autoriza apresentação final ou assinatura.
- **FR-024**: Com base no serviço e nas informações coletadas, o Justina deve gerar uma lista documental em rascunho interno a partir de uma versão aprovada para esse serviço e vinculá-la ao atendimento e ao seu parceiro comercial identificado desde o cadastro. Usuário interno autorizado pode ajustar itens antes do envio, com autoria, motivo e histórico. O envio explícito publica a revisão ao parceiro vinculado, registra autoria e momento e solicita aviso sem conteúdo sensível. O parceiro consulta somente a revisão enviada; documentos iniciais continuam sujeitos ao vínculo autorizado do atendimento. Sem lista aprovada, o envio deve ficar pendente. Repetir o envio não deve duplicar publicação ou intenção de aviso; falha do aviso não desfaz a publicação.
- **FR-025**: O parceiro autorizado deve poder enviar PDFs para itens da lista, incluindo extratos e contratos bancários quando solicitados; cada arquivo deve manter vínculo com atendimento, item, remetente e data. Arquivos anteriores à lista devem permanecer vinculados até classificação autorizada.
- **FR-026**: Comercial e parceiro autorizado devem ver itens com arquivo recebido e itens pendentes; na primeira entrega, esse estado não equivale a suficiência documental.
- **FR-027**: A área comercial deve exibir em texto etapa, estado e pendências; mudanças devem decorrer de respostas ou eventos confirmados e conservar histórico.

**Notificações e falhas — entrega inicial**

- **FR-028**: Usuários internos devem poder receber, conforme evento e preferência, notificações no navegador ou aplicativo instalado e mensagens privadas no Teams; parceiros devem poder receber notificações no navegador ou aplicativo instalado para suas ações.
- **FR-029**: Convites e alterações de reunião no fluxo do parceiro devem ser comunicados por e-mail com MIME iCalendar `METHOD:REQUEST`; avisos operacionais devem indicar ação e levar usuário autorizado ao atendimento, sem conteúdo sensível no push.
- **FR-030**: Falha de entrega de aviso não deve remover tarefa ou pendência do Justina; a falha deve ficar identificável para acompanhamento.

**Análise jurídica — evolução 1**

- **FR-031**: O jurídico deve poder conferir documentos recebidos, avaliar sua suficiência, pedir complemento ao parceiro e manter o atendimento na etapa 3 enquanto houver insuficiência.
- **FR-032**: Somente após o jurídico conferir o recebimento e liberar o documento para análise, o Justina deve poder propor a extração de informações de PDFs com texto ou páginas em imagem, vinculando cada dado ao documento de origem e permitindo que o jurídico confirme, corrija ou rejeite resultados incertos.
- **FR-033**: Com documentação suficiente, o Justina deve cruzar dados documentais conferidos com a ata, apontar divergências e preparar parecer a partir de modelo de apresentação adequado ao cliente, contendo o problema relatado, constatações, serviço, escopo, valores e honorários propostos e condições de pagamento. O parecer deve permitir leitura e identificação clara da proposta comercial.
- **FR-034**: O jurídico deve poder revisar, pedir ajustes e aprovar uma versão específica do parecer; somente a versão aprovada pode ser liberada para apresentação ao cliente. Alteração posterior exige nova aprovação.

**Contratação — evolução 2**

- **FR-035**: Após aprovação jurídica do parecer, o Justina deve disponibilizar a versão aprovada e as condições propostas a usuário autenticado e autorizado para apresentação ao cliente fora da Justina. A resposta obtida deve ser registrada por usuário autorizado, vinculada ao atendimento e à versão apresentada, com autoria e momento; não há portal ou acesso temporário do cliente final.
- **FR-036**: Em recusa, a oportunidade deve ser encerrada com motivo; em pedido de ajuste, a nova versão do parecer retorna à aprovação jurídica; mudança de escopo retorna antes à análise documental e jurídica.
- **FR-037**: Após concordância do cliente com a proposta, o Justina deve complementar o pré-contrato com informações documentais conferidas e termos acordados, preservando a origem e as versões. O jurídico deve revisar e aprovar a versão final completa; qualquer alteração posterior invalida sua aprovação para assinatura.
- **FR-038**: Somente contrato final completo e aprovado pelo jurídico pode ser enviado à Clicksign para assinatura digital de todas as partes exigidas.
- **FR-039**: O Justina deve acompanhar cada assinatura exigida e poder lembrar signatários pendentes; sem confirmação de todas, não deve abrir caso.
- **FR-040**: Confirmadas todas as assinaturas exigidas, o Justina deve abrir caso e arquivar contrato assinado, preservando vínculo com o atendimento.

**Execução — evolução 3**

- **FR-041**: Depois da abertura do caso, o Justina deve criar tarefas iniciais, informar financeiro e controladoria e acompanhar etapas e pendências do serviço executado pela Goulart.
- **FR-042**: O acompanhamento da execução deve permitir apurar indicadores operacionais a partir dos estados e eventos registrados.

**Retenção provisória — entrega inicial**

- **FR-043**: Enquanto o escritório não definir a política de retenção, o Justina deve manter conteúdo de reuniões, atas e documentos sob os controles de acesso aplicáveis, sem exclusão automática baseada em prazo. A ausência dessa política não impede a entrada em produção da entrega inicial.

**Instalação e dados locais dos aplicativos — entrega inicial**

- **FR-044**: O dashboard interno para computadores e a área dedicada dos parceiros para dispositivos móveis devem permitir instalação como aplicativos web, cada um com identidade, navegação e instruções de instalação próprias. Em ambas as áreas, os fluxos essenciais disponíveis ao perfil devem funcionar por teclado sem armadilhas, manter foco visível, identificar controles e mensagens de erro por texto e expor etapa, estado e pendências sem depender de cor. Os fluxos devem ser verificáveis com leitor de tela em dispositivos compatíveis; os layouts devem responder aos tamanhos desses dispositivos.
- **FR-045**: Cada aplicativo instalado deve informar estado de conexão, última sincronização e disponibilidade de versão nova; a atualização da interface deve preservar a versão anterior se o download falhar e oferecer ao usuário a ativação da nova versão quando estiver pronta.
- **FR-046**: Sem conexão, a interface instalada pode abrir e explicar o que está indisponível. Envio de lead ou PDF, alteração de permissões, agendamento, reagendamento, ata, pré-contrato e demais ações que exigem confirmação do servidor não podem ser apresentadas como concluídas nem guardadas para envio automático nesta entrega.
- **FR-047**: Manter resumos de atendimentos no dispositivo exige opção explícita, separada por usuário e dispositivo, inicialmente desativada. Somente identificador local não nominativo, etapa, estado resumido, contagem de pendências e momento da última sincronização são elegíveis; nomes, contatos, motivo, texto de pendências, detalhes da reunião, ata, documentos, dados extraídos, modelos, minutas, pareceres, contratos, tokens e credenciais não são elegíveis.
- **FR-048**: O usuário pode revogar a opção e apagar os resumos locais a qualquer momento. Os resumos expiram após 24 horas da última sincronização autorizada, não são renovados offline e são apagados no logout, troca de conta ou detecção online de perda de permissão. A revogação remota durante falta de conexão não pode apagar imediatamente o dispositivo; a interface deve sinalizar esse limite e não mostrar resumos após o prazo.
- **FR-049**: Resumos opcionais devem ficar separados por área, usuário e dispositivo, protegidos por criptografia local com segredo fornecido pelo usuário e não armazenado pelo aplicativo. Após reabrir o aplicativo sem conexão, a leitura exige esse segredo; perda do segredo implica apagar e sincronizar novamente quando houver conexão.
- **FR-050**: Dados autenticados, avisos com conteúdo sensível e arquivos jurídicos não podem ficar disponíveis sem conexão nem ser guardados automaticamente no dispositivo. Se os dados locais opcionais não puderem ser guardados, o aplicativo deve comunicar a falha sem simular persistência.

**Cadastro de parceiros e acesso dos contatos — entrega inicial**

- **FR-051**: O cadastro de parceiro comercial deve permitir classificar o parceiro como pessoa física ou jurídica e registrar seus dados de identificação, endereço e cidade. Para pessoa física, deve usar nome completo e CPF; para pessoa jurídica, razão social e CNPJ. O sistema não deve exigir CNPJ de pessoa física.
- **FR-052**: A configuração do nível de acesso e das permissões de um contato deve ocorrer no mesmo fluxo de cadastro ou edição, que deve apresentar um resumo do acesso resultante antes de salvar.
- **FR-053**: Para iniciar o primeiro acesso ou uma nova sessão de um contato de parceiro ativo, o Justina deve aceitar apenas e-mail previamente cadastrado e enviar uma mensagem clara, alinhada à identidade visual do produto, com link para a página de autenticação, código de acesso e indicação de validade de dez minutos. A apresentação do código válido na página deve iniciar a sessão sem exigir criação ou administração de senha pela equipe interna.
- **FR-054**: O código de acesso deve ser de uso único, ser recusado após dez minutos e ser invalidado após uso ou substituição por novo pedido. E-mails não cadastrados na área parceira devem receber aviso de cadastro não encontrado. E-mails não cadastrados e contatos ou parceiros inativos não devem receber código utilizável nem obter sessão. Contatos bloqueados e parceiros inativos não devem manter acesso aos dados ou às ações do sistema.
- **FR-055**: Administradores e advogados internos podem cadastrar e consultar leads e enviar e ler documentos PDF. Contatos de parceiros podem cadastrar e consultar leads, enviar documentos e enviar e ler PDFs somente para atendimentos vinculados ao próprio parceiro e autorizados às concessões daquele contato. A API deve validar sessão, papel/ação, parceiro e recurso em cada operação; ações não enumeradas, incluindo as vagas referidas como “e afins”, continuam sem autorização até concessão explícita.

### Key Entities *(include if feature involves data)*

- **Parceiro comercial**: tipo de pessoa física ou jurídica, nome completo e CPF ou razão social e CNPJ conforme o tipo, endereço, cidade e estado cadastral. Um parceiro pode ter vários contatos de acesso.
- **Contato de parceiro e usuário**: nome e e-mail de cada contato, parceiro associado, estado individual de acesso, nível atribuído, recursos e ações permitidos e preferência de visibilidade dos menus; cada pessoa autenticada representa sua própria conta e respeita o escopo máximo do parceiro.
- **Perfil e permissão**: níveis reutilizáveis e permissões por módulo, recurso, ação e conteúdo, inclusive inteligência artificial; o nível de cada contato é limitado pelo escopo do parceiro, e a preferência de menu não concede autorização.
- **Lead e atendimento**: dados iniciais, tipo obrigatório de cliente, CPF/CNPJ normalizado, razão social para pessoa jurídica, origem técnica do cadastro, origem de captação, parceiro comercial obrigatório desde o cadastro, usuário autor do registro, comercial responsável, etapa, estado, temperatura, próxima ação e data/hora, pendências e histórico; agrega reunião, ata, documentos e versões. O CPF/CNPJ completo é visível somente à equipe interna e mascarado na área do parceiro. Cadastro pela equipe interna em nome de parceiro preserva o vínculo e a autoria distintos; não há atendimento sem parceiro. Próximas ações são conteúdo operacional interno.
- **Configuração de distribuição**: modo manual ou rodízio automático, estado da configuração e comerciais ativos elegíveis; alterações preservam autoria e momento.
- **Cliente final referenciado**: nome, contato, e-mail e demais informações necessárias ao atendimento, registrados por usuário autorizado; não possui conta, credenciais ou acesso temporário à Justina. Seu cadastro como pessoa atendida não equivale a usuário de parceiro comercial.
- **Participante e reunião**: convidados, horário, histórico de reagendamentos, ocorrência confirmada, evento e link da reunião por voz no Teams.
- **Conteúdo da reunião, ata e dado conferido**: registro associado à reunião; relato do cliente, acordos, serviço, escopo, valores e honorários; campo proposto, confirmado, corrigido ou pendente, com origem, autoria e histórico.
- **Modelo e minuta contratual**: serviço e tipo aplicáveis, aprovação e versão do modelo; pré-contrato da reunião, versões complementadas, estado, pendências e aprovação jurídica da versão final.
- **Lista e item documental, documento e dado extraído**: serviço e versão aprovada da lista, ajustes autorizados por atendimento, item solicitado, arquivo PDF recebido, vínculos, origem, data, estado de conferência e informações propostas ou confirmadas.
- **Parecer de apresentação comercial**: modelo, contexto do caso, constatações, proposta, condições e versões propostas, revisadas e aprovadas pelo jurídico, a partir da evolução 1.
- **Resposta, assinatura e caso**: resposta vinculada às versões apresentadas; signatários e confirmações; caso e contrato assinado, a partir da evolução 2.
- **Notificação e evento de histórico**: destinatário, ação, entrega ou falha, autoria e momento da mudança, sem conteúdo sensível no aviso.
- **Preferência local do aplicativo**: consentimento por usuário e dispositivo, instante de última sincronização, versão de autorização e prazo dos resumos mínimos; o conteúdo opcional é exclusivamente local e não altera o histórico jurídico retido no servidor.

## Success Criteria *(mandatory)*

### Measurable Outcomes

Os critérios **SC-001 a SC-006** e **SC-010 a SC-015** avaliam a entrega inicial em homologação com usuários representativos. **SC-007 a SC-009** aplicam-se apenas às evoluções indicadas.

**Regra de amostragem para os critérios com limiar de 90%**: usar participantes distintos em sessões individuais, exceto quando o critério exigir uma dupla. SC-001 usa no mínimo 10 duplas distintas, cada uma formada por um parceiro comercial e um usuário comercial interno. SC-006 usa no mínimo 10 parceiros e 10 usuários comerciais internos, exigindo sucesso de pelo menos 9 participantes em cada grupo. SC-009 usa no mínimo 10 clientes em sessões individuais, fora da Justina. SC-014 usa no mínimo 10 administradores; SC-015 usa no mínimo 10 integrantes da equipe interna. Para amostras maiores, o limiar de cada perfil/critério exige pelo menos `ceil(0,90 × N)` sucessos. Registrar antes da coleta a amostra e os perfis previstos; registrar depois N previsto e realizado, numerador, denominador, percentual e resultados individuais não nominativos. Avaliar separadamente os cenários de segurança que exigem 100%; eles não entram no denominador de usabilidade.

- **SC-001**: Em pelo menos 90% das sessões de teste com uma dupla parceiro comercial e comercial interno, o primeiro registra um lead válido e o segundo localiza o atendimento na fila sem ajuda; o fluxo completo termina em até 3 minutos.
- **SC-002**: Em 100% dos testes do fluxo de reunião solicitado pelo parceiro no ambiente de homologação, o comercial encaminhado tem push enfileirado para cada inscrição ativa e e-mail com as opções; após colar um link HTTPS do Teams e confirmar a opção, a caixa de teste do parceiro, cliente e comercial recebe convite iCalendar com a opção, fuso, link informado e remetente `controladoria@advgoulart.com.br` em até 5 minutos. O Justina não cria reunião nem evento no calendário. Falha de entrega permanece identificável sem apresentar aceitação SMTP como entrega final.
- **SC-003**: Em 100% dos testes de opção ausente, inválida ou passada, a confirmação é recusada sem marcar reunião, persistir link ou enfileirar convites.
- **SC-004**: Em 100% das reuniões por voz com conteúdo disponível e autorização registrada usadas na homologação, a ata apresenta relato do cliente, acordos e condições comerciais identificáveis; dados ausentes ou incertos permanecem pendentes. Sem autorização registrada, a geração automática é bloqueada e a ata pode ser registrada manualmente. Em 100% dos pré-contratos gerados, a versão do modelo é identificável e o estado não indica aprovação jurídica. Confirmar uma ata elegível dispara a geração do pré-contrato; repetição da confirmação ou da retomada não duplica a minuta, e bloqueios da geração preservam a ata confirmada.
- **SC-005**: Em 100% dos testes de acesso entre parceiros, por usuário interno sem permissão ou por pessoa sem sessão válida, por navegação ou link direto, atendimentos, documentos e atas sem vínculo autorizado não são exibidos nem modificáveis. Nenhuma jornada concede acesso à Justina ao cliente final, inclusive por link temporário.
- **SC-006**: Pelo menos 90% dos usuários comerciais e parceiros do piloto identificam a etapa do atendimento e os documentos pendentes sem orientação externa.
- **SC-007** *(evolução 1)*: Em 100% dos testes com PDFs de texto e de páginas em imagem, o jurídico consegue localizar a origem dos dados propostos e validar ou rejeitar informações incertas antes de aprovar o parecer; nenhum parecer não aprovado é apresentado ao cliente.
- **SC-008** *(evolução 2)*: Em 100% dos testes de contratação, o contrato só é enviado para assinatura após concordância do cliente, complementação dos dados e aprovação jurídica da versão final; o caso permanece fechado até confirmação de todas as assinaturas exigidas.
- **SC-009** *(evolução 1)*: Em sessão supervisionada de homologação com cópia de teste de um parecer aprovado, fora da Justina e sem conceder acesso ao cliente final, pelo menos 90% dos clientes participantes do piloto conseguem localizar o problema analisado, o serviço proposto e as condições comerciais em até 3 minutos, sem orientação externa.
- **SC-010** *(entrega inicial)*: Em 100% dos testes sem política de retenção definida, conteúdo de reuniões, atas e documentos permanecem disponíveis a usuários autorizados e não são excluídos automaticamente por prazo.
- **SC-011** *(entrega inicial)*: Em ambas as áreas, testes em navegador desktop e móvel compatível demonstram instalação, abertura da interface sem rede, indicação da falta de conexão e atualização controlada; nenhuma operação dependente do servidor é apresentada como concluída offline.
- **SC-012** *(entrega inicial)*: Em 100% dos testes de opção local, somente campos de FR-047 ficam disponíveis offline após desbloqueio; logout, revogação local e expiração em 24 horas removem os resumos; perda de permissão detectada online os remove antes de nova exibição; nenhum documento, dado pessoal ou credencial fica guardado no dispositivo pelo aplicativo.
- **SC-013** *(entrega inicial)*: Em 100% dos roteiros de homologação dos fluxos essenciais das duas áreas — administração e fila no dashboard; consulta de atendimento e envio de PDF na área parceira; instalação, estado de conexão e leitura offline autorizada em ambas — teclado e leitor de tela permitem identificar controles, erros, etapa e pendências e concluir as ações disponíveis ao perfil sem bloqueio. Registrar por roteiro o público, dispositivo, navegador, tecnologia assistiva, resultado e impedimentos.
- **SC-014** *(entrega inicial)*: Em pelo menos 90% das sessões de homologação, um administrador cadastra um parceiro pessoa jurídica e dois contatos com nível de acesso atribuído em até oito minutos; em 100% dos testes, um contato ativo autentica-se com código enviado ao e-mail cadastrado, um código expirado, consumido ou substituído não concede sessão, e contatos de parceiros distintos não acessam dados fora do próprio escopo.
- **SC-015** *(entrega inicial)*: Em pelo menos 90% dos testes, um integrante interno cadastra ou edita o nível, os recursos e a visibilidade dos menus de um contato em até dois minutos, sem ajuda externa. Em 100% dos testes, o resumo prévio corresponde às permissões efetivas, os menus seguem a configuração salva e links diretos não permitem ações sem autorização.
- **SC-016** *(entrega inicial)*: Em 100% dos testes de CRM, o cadastro de parceiro exige uma temperatura inicial válida e a fila interna exibe o mesmo valor; usuários internos autorizados podem atualizá-la com revisão atual; campos de próxima ação não aparecem nos cartões do Kanban nem para a audiência parceira. Mudanças de acompanhamento permanecem auditadas no detalhe interno.

## Assumptions

- O acesso à Justina é restrito à equipe interna e aos parceiros comerciais autenticados e autorizados. Contato com o cliente final, combinação de horário e apresentação da proposta ocorrem fora da Justina; o sistema registra informações e respostas por seus usuários autorizados. Convites do Teams e assinatura na Clicksign permanecem externos e não constituem login na Justina. Todo atendimento exige parceiro comercial desde o cadastro; registros feitos pela equipe interna em nome dele preservam a autoria do usuário interno.
- Parceiros comerciais podem ser pessoas físicas ou jurídicas e seguem o mesmo fluxo de administração, com campos de identificação adequados ao tipo; no parceiro pessoa física, o próprio parceiro pode ser seu contato de acesso, enquanto uma pessoa jurídica pode ter múltiplos contatos.
- O escritório definirá os nomes e os conjuntos iniciais dos níveis de acesso reutilizáveis; a equipe interna poderá ajustar recursos, ações e visibilidade de menus para cada contato sem ultrapassar o escopo do parceiro.
- A autenticação sem senha por código de e-mail aplica-se aos contatos de parceiros comerciais no primeiro acesso e nas autenticações seguintes. O código é individual, de uso único e válido por dez minutos; a equipe interna cadastra e bloqueia contatos, mas não define nem recupera senhas para eles. As credenciais e a autenticação da equipe interna continuam sob a política de acesso interna do produto.
- A entrega inicial começa com atribuição manual; o administrador pode ativar rodízio automático entre comerciais ativos para novos leads. A configuração não altera automaticamente responsáveis já definidos.
- O negócio definirá participantes dos convites, signatários exigidos por tipo de contrato e a relação integral de dados que compõem contrato completo; a primeira entrega registra os insumos explicitamente informados e mantém outras lacunas visíveis. A evolução 2 só pode fechar seus contratos funcionais e testes de contratação após a aprovação da matriz de campos obrigatórios e signatários pelo negócio.
- O negócio aprovará e manterá modelos contratuais, modelos de parecer, a matriz de compatibilidade de modelos e listas documentais por serviço. Os critérios concretos dessa matriz devem ser aprovados antes dos testes de seleção e da geração automática do pré-contrato. O Justina não inventa cláusulas nem documentos obrigatórios.
- O negócio definirá eventos que geram lembretes, frequência e preferências de canal. Falha de aviso não altera o estado do atendimento.
- Disponibilidade, eventos e conteúdo registrado da reunião dependem de acesso autorizado aos serviços Microsoft 365. A assinatura digital dos contratos depende da disponibilidade da Clicksign. Indisponibilidades deixam pendência visível, sem simular conclusão.
- A reunião por voz terá registro de conteúdo utilizável para elaborar a ata automática quando houver autorização registrada no Justina. A forma de obtenção do conteúdo e os requisitos para coletar essa autorização serão definidos no planejamento e na operação do escritório.
- O escritório ainda definirá os papéis que podem conceder e revogar autorização de uso do conteúdo da reunião e o tratamento dos artefatos já derivados após revogação. Até essa definição e aprovação, a geração automática permanece desabilitada e a ata manual continua disponível.
- Regras legais específicas e critérios de suficiência documental não foram informados e exigem definição do negócio antes de incorporá-los ao fluxo correspondente. Os prazos de retenção ainda serão definidos pelo escritório; até lá, a entrega inicial mantém conteúdo de reuniões, atas e documentos sem exclusão automática baseada em prazo.
- Conteúdo produzido por inteligência artificial é sempre proposta sujeita a conferência; aprovação jurídica e confirmação das assinaturas são atos distintos e explícitos.
