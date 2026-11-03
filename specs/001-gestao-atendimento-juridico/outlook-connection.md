# Conexão individual do Outlook

## Uso

No dashboard autenticado, abrir **Minha agenda** no cabeçalho ou `/profile/calendar`.
Com a integração ativada, escolher **Conectar minha conta Microsoft**, entrar na
conta que contém a agenda e aceitar a solicitação de leitura apresentada pela
Microsoft. O Dashboard redireciona ao login e consentimento pelo fluxo OAuth;
nenhuma senha Microsoft é solicitada ou armazenada pela Justina. Se a integração
ainda não estiver configurada, **Abrir Microsoft Entra** leva ao cadastro da
aplicação que precisa ser feito uma vez para o ambiente; isso não autoriza uma
agenda individual.
Todo integrante interno ativo pode iniciar essa autorização e conectar a própria
conta; a rota não exige papel de administrador do Dashboard. A configuração do
aplicativo Microsoft é feita uma vez para o ambiente. A autorização de calendário
é delegada e individual. Uma política do Microsoft 365 ainda pode exigir que um
administrador da organização aprove o consentimento.
Após o retorno, consultar uma data para visualizar intervalos livres e ocupados
de 30 minutos, entre 8h e 18h no fuso do dispositivo. Essa janela é uma consulta,
não uma declaração de horário de trabalho do comercial. Compromissos recorrentes,
tentativos e de dia inteiro que bloqueiam o período são considerados ocupados.
Uma falha de consulta não produz horários livres. Desvincular apaga os tokens
armazenados pela Justina; a autorização Microsoft pode ser revogada no portal da conta.

## Configuração do ambiente

1. Abrir `https://entra.microsoft.com` com uma conta administradora da organização.
2. Ir a **Identidade → Aplicativos → Registros de aplicativo → Novo registro**.
   Nomear `Justina — Agenda` e selecionar contas somente deste diretório.
3. Em **URI de redirecionamento**, selecionar **Web** e informar
   `https://dashboard.localhost:8443/api/v1/me/outlook/callback` para este ambiente local.
   Em produção, cadastrar também a origem HTTPS real do dashboard com o mesmo caminho.
4. Na visão geral, copiar **ID do aplicativo (cliente)** e **ID do diretório (locatário)**.
5. Em **Permissões de API → Adicionar permissão → Microsoft Graph → Permissões
   delegadas**, selecionar `User.Read` e `Calendars.ReadBasic`. Se a política da
   organização exigir, um administrador concede o consentimento para o tenant.
6. Em **Certificados e segredos → Novo segredo do cliente**, criar o segredo e
   copiar seu **valor** para o arquivo privado `deploy/local/.env.dev`:
   `OUTLOOK_CLIENT_ID`, `OUTLOOK_TENANT_ID`, `OUTLOOK_CLIENT_SECRET`.
   O valor só fica visível na criação. Controlar a expiração e substituí-lo antes do vencimento.
7. Recriar somente a API para carregar os dados:
   `docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml up -d --no-deps api`.
   Abrir **Minha agenda → Conectar minha conta Microsoft** e concluir o consentimento da própria conta.

Referências: [consentimento com authorization code e PKCE](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-auth-code-flow)
e [leitura da calendarView](https://learn.microsoft.com/en-us/graph/api/calendar-list-calendarview?view=graph-rest-1.0).

Registrar uma aplicação Web no Microsoft Entra do tenant da equipe. Cadastrar o
endereço de retorno exato, por exemplo
`https://dashboard.localhost:8443/api/v1/me/outlook/callback` em desenvolvimento.
Conceder permissões delegadas `User.Read` e `Calendars.ReadBasic`, com
`offline_access` para renovação. O tenant pode exigir consentimento do administrador.
Não conceder permissão de escrita de calendário a esse registro.

No servidor configurar `OutlookConnection:TenantId`, `ClientId`, `ClientSecret`
e `RedirectUri`. No Docker local usar `OUTLOOK_TENANT_ID`, `OUTLOOK_CLIENT_ID`
e `OUTLOOK_CLIENT_SECRET` no arquivo de ambiente privado. Nunca versionar o segredo.
Aplicar a migração `IndividualOutlookConnections` antes de iniciar a API atualizada.

## Arquitetura e segurança

Fatia `Features/CalendarConnections`, com handler de aplicação chamado pelos
endpoints. A conexão pertence ao usuário interno autenticado; outro usuário ou
parceiro não recebe acesso ao token nem à agenda. Autorizar usa code flow com
PKCE, challenge aleatório de dez minutos, vinculado à sessão, consumido atomicamente.
Refresh token e verifier usam ASP.NET Data Protection com o keyring do host.
O cliente recebe somente conta e intervalos ocupados, sem conteúdo dos eventos.
O endpoint da agenda faz apenas GET no Graph. Não cria, altera ou aceita eventos.

Convites, acompanhamento de respostas, consulta cruzada de outros comerciais e
comparação das sugestões enviadas pelo parceiro pertencem à evolução do agendamento.
O teste com conta real depende de um registro Entra e consentimento válidos; não
considerar esse gate validado apenas com testes locais.
