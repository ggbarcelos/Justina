# Conexão individual do Outlook

## Experiência da equipe

No Dashboard, abrir **Minha agenda** ou `/profile/calendar` e clicar em
**Conectar conta Microsoft**. Há um único conector Microsoft para Outlook.com
pessoal gratuito e Microsoft 365 de trabalho ou escola; a pessoa escolhe a conta ao
entrar na tela Microsoft e autoriza a consulta de horários e a criação de reuniões
na própria agenda. A Justina não solicita nem armazena a senha Microsoft. Não é
necessário abrir o Microsoft Entra nem cadastrar aplicativos no perfil de cada
integrante.

Na tela de autorização, a aplicação deve aparecer com o nome **Justina**. Esse nome
vem do cadastro central do aplicativo Microsoft e não pode ser definido por cada
usuário do Dashboard. A conexão consulta somente início, fim e ocupação dos eventos.
Quando esse comercial é escolhido para uma reunião, a Justina cria o evento Teams
na agenda conectada e envia convites por e-mail ao parceiro solicitante, ao cliente
e aos participantes internos. A conexão não altera outros compromissos. A pessoa
pode desvincular a própria agenda no Dashboard. Parceiro e cliente não precisam
conectar calendário à Justina. Uma política da organização Microsoft 365 pode exigir
aprovação da equipe de TI para consentimento.

Quando a integração central ainda não estiver ativada, o Dashboard informa que a
autorização é individual e que o login Microsoft ainda não está disponível no
ambiente. Um administrador do Dashboard não precisa aprovar cada usuário. O usuário
final não recebe um link para fazer a configuração técnica.

Após conectar, a consulta do dia atual inicia automaticamente. O calendário mensal
permite navegar entre meses e escolher um dia; ao selecionar, uma nova consulta
substitui a anterior. A coluna do dia mostra intervalos livres e ocupados de
30 minutos, entre 8h e 18h no fuso do dispositivo. Essa janela é uma consulta, não
uma declaração de horário de trabalho do comercial. Compromissos recorrentes,
tentativos e de dia inteiro que bloqueiam o período são considerados ocupados.
Uma falha de consulta não produz horários livres.

## Preparação única da aplicação Justina

Esta etapa é feita pela equipe responsável pela implantação, uma vez por ambiente;
cada integrante só faz o login e o consentimento individual:

1. No Microsoft Entra, criar um registro de aplicativo Web chamado exatamente
   **Justina**.
2. Em **Tipos de conta com suporte**, selecionar **Contas em qualquer diretório
   organizacional (qualquer locatário do Microsoft Entra) e contas pessoais da
   Microsoft**. Isso permite Outlook.com pessoal e Microsoft 365.
3. Em **Autenticação**, adicionar uma plataforma **Web** com o URI de retorno exato:
   `https://dashboard.localhost:8443/api/v1/me/outlook/callback` para o ambiente
   local. Em cada ambiente publicado, adicionar também o endereço HTTPS real do
   Dashboard com o mesmo caminho.
4. Em **Permissões de API → Microsoft Graph → Permissões delegadas**, habilitar
   `User.Read` e `Calendars.ReadWrite`. Não conceder permissões de aplicação para
   essa conexão. `offline_access` é solicitado pelo fluxo para renovar a conexão e
   não dá acesso adicional ao calendário.
5. Em **Certificados e segredos**, criar um segredo do cliente e guardá-lo somente
   no cofre de segredos do ambiente. Ele é usado pelo servidor Justina e nunca
   deve ser fornecido aos integrantes ou enviado ao código cliente.
6. Configurar no servidor `OutlookConnection:ClientId`,
   `OutlookConnection:ClientSecret` e `OutlookConnection:RedirectUri`. No Docker
   local, informar `OUTLOOK_CLIENT_ID` e `OUTLOOK_CLIENT_SECRET` no arquivo privado
   `deploy/local/.env.dev`; o compose monta o URI de retorno local automaticamente.
   Não há `TenantId`: os endpoints de autorização e troca de token usam a autoridade
   `common` para aceitar os dois tipos de conta.
7. Aplicar a migração `IndividualOutlookConnections` e reiniciar a API. Depois,
   cada integrante conecta a própria conta em **Minha agenda**.

A organização do usuário pode restringir consentimento de aplicativos externos mesmo
quando a permissão delegada não exige aprovação administrativa por padrão. Nesse
caso, a equipe de TI do respectivo Microsoft 365 precisa aprovar o aplicativo uma
vez para a organização. A conta pessoal Outlook.com segue o consentimento individual.

Referências oficiais: [registro de aplicativo e tipos de conta](https://learn.microsoft.com/en-us/graph/auth-register-app-v2),
[autoridade `common` para contas pessoais e corporativas](https://learn.microsoft.com/en-us/entra/identity-platform/v2-protocols-oidc),
[permissão delegada `Calendars.ReadWrite`](https://learn.microsoft.com/en-us/graph/permissions-reference),
[criação de evento e envio de convites no Graph](https://learn.microsoft.com/en-us/graph/api/user-post-events?view=graph-rest-1.0) e
[URI de retorno](https://learn.microsoft.com/en-us/entra/identity-platform/how-to-add-redirect-uri).

## Arquitetura e segurança

Fatia `Features/CalendarConnections`, com handler de aplicação chamado pelos
endpoints. A conexão pertence ao usuário interno autenticado; outro usuário ou
parceiro não recebe acesso ao token nem à agenda. A autoridade `common` permite que
a mesma aplicação seja usada por contas organizacionais e pessoais; a validação
efetiva depende de a aplicação Microsoft estar registrada com os dois tipos de conta.
O fluxo de autorização usa code flow com PKCE, desafio aleatório de dez minutos,
vinculado à sessão e consumido atomicamente. Refresh token e verifier usam ASP.NET
Data Protection com o keyring do host. O cliente recebe somente a conta conectada e
intervalos ocupados, sem conteúdo dos eventos. Disponibilidade usa `Calendars.Read`;
a confirmação de reunião renova token com `Calendars.ReadWrite` e cria evento no
calendário do próprio usuário por `/me/events`. Consentimento de leitura não basta
para escrever; conexões antigas devem ser reconectadas. O evento contém os e-mails do
parceiro solicitante, cliente e comercial interno. O parceiro externo não precisa de
consentimento Microsoft. O teste com conta real depende do registro central, do
segredo de servidor e de consentimento válidos; testes locais não validam esse gate.

## Histórico de consentimento e consulta de disponibilidade — revisão de 2026-11-03

Esta revisão descreve o primeiro conector, que era somente de leitura. O fluxo atual
foi ampliado em 2026-11-20 conforme a seção seguinte.

O login e a renovação de token retornaram HTTP 200 no ambiente local, mas a consulta
de agenda com `Calendars.ReadBasic` retornou HTTP 403. O conector agora solicita
`Calendars.Read`, sempre delegado e somente de leitura. Embora a documentação
Microsoft liste ReadBasic como suficiente para calendarView, o nível Read é usado
para compatibilidade com a conexão pessoal Outlook.com observada no ambiente.
A troca de escopo exige novo consentimento explícito do usuário; não há elevação
automática, consentimento administrativo ou permissão de escrita. A consulta usa
`/me/calendar/calendarView` e seleciona somente `start,end,showAs,isCancelled`.

Token existente não comprova que a disponibilidade possa ser lida. Recusa 401/403
do Graph ou necessidade de novo consentimento na renovação retorna HTTP 409 com
`reconnectRequired=true`. A interface apresenta **Autorizar leitura da agenda**,
sem mostrar horários livres. Outras falhas retornam 502 e mantêm o estado de
disponibilidade não confirmada. Logs registram somente operação, status e código
normalizado do provedor; não registram tokens, mensagens Microsoft ou eventos.
A marca Sincronizada só aparece depois de uma consulta bem-sucedida.

O calendário é uma projeção de disponibilidade: não exibe título, descrição ou
participantes, não edita compromissos e não grava no calendário. Dias sem consulta
não recebem indicação de livres. Trocas rápidas de dia cancelam consultas antigas.
A reconexão com a conta real e a consulta após o novo consentimento continuam como
gate externo até haver evidência de sucesso; os testes com respostas simuladas não
substituem esse gate.

## Criação de reuniões e convites — revisão de 2026-11-20

A permissão delegada `Calendars.ReadWrite` foi adicionada ao registro Microsoft
**Justina**, junto de `User.Read` e `Calendars.Read`; nenhuma permissão de aplicação
nem consentimento administrativo global foi configurado. O Graph exige
`Calendars.ReadWrite` delegada para criar um evento no calendário do usuário. Cada
comercial interno precisa reconectar a própria conta e consentir novamente, pois os
tokens anteriores só tinham permissão de leitura. A seleção da reunião usa o evento
da opção do parceiro, cria a reunião Teams no `/me/events` do comercial escolhido e
envia convites do Graph aos endereços do contato parceiro, cliente e comercial
interno. Parceiro e cliente não conectam calendário à Justina. A agenda só fica
confirmada após leitura de retorno verificar horário, participantes e link Teams.

O envio de convite é produzido pela criação do evento Graph com participantes; a
documentação da Microsoft registra que o serviço envia as solicitações a todos os
participantes incluídos no evento
([Create event](https://learn.microsoft.com/en-us/graph/api/user-post-events?view=graph-rest-1.0)).
O consentimento individual dos colaboradores e o recebimento em caixas reais ainda
precisam de validação no ambiente privado; testes simulados não comprovam entrega.

Validação local desta revisão: builds da API e do Dashboard concluídos;
12/12 testes de integração de Outlook passaram com PostgreSQL descartável;
4/4 testes de navegador passaram com respostas Microsoft simuladas, cobrindo
seleção de dia, navegação mensal, intervalos ocupados, falha sem horários livres,
desvinculação e retorno ao consentimento. Telas desktop e 390 px inspecionadas.
API e Dashboard locais foram reconstruídos e atualizados. O teste da conta real
continua pendente do novo consentimento individual `Calendars.Read`.
