# Implantação da Justina na Hostinger

O workflow **Justina CI/CD** valida o Compose e executa as suítes unitárias, de integração e de navegador em Docker isolado a cada push e pull request. Cada push na `main`, incluindo merges de pull requests, inicia o fluxo de publicação. Após os testes, o GitHub Actions publica as quatro imagens por commit no GHCR. A etapa de deploy verifica a prontidão de produção, transfere o Compose e implanta as imagens pelos respectivos digests. O disparo manual pela `main` permanece disponível em **Actions → Justina CI/CD → Run workflow**.

A VPS confirmada no hPanel é a `srv2151209.hstgr.cloud` (`187.53.106.40`), com Ubuntu 24.04 e Portainer. O Compose usa o Docker Engine desse servidor. O Portainer pode acompanhar os contêineres. O PostgreSQL roda na VPS e o Supabase fornece o Storage privado.

Os endereços previstos são `https://painel.advgoulart.com.br:8443` e `https://parceiros.advgoulart.com.br:9444`. Como alternativa temporária, configure o Dashboard com o IPv4 da VPS e o Portal com o hostname atribuído pela Hostinger. O certificado deve incluir o IPv4 como IP SAN e o hostname como DNS SAN. A API exige hosts distintos para os cookies de cada público. A porta 443 fica disponível para o site institucional.

## Preparar a VPS e o GitHub

1. Confirme na VPS o Docker Engine, o plugin Docker Compose com suporte a `up --wait`, a arquitetura (`uname -m`) e a disponibilidade de `bash`, `flock`, `jq`, `curl` e `tar`. Verifique quem usa as portas 8443 e 9444 e se a rede `172.30.12.0/29` está livre. Se já houver proxy na porta, planeje a integração antes de ativar este Compose. Somente o proxy da Justina publica portas.
2. Configure os dois hosts públicos da VPS e um certificado público cuja cadeia cubra ambos. O proxy atende HTTPS em 8443 para o Dashboard e 9444 para o Portal do Parceiro. Planeje a renovação dos arquivos TLS e recrie o proxy após renová-los para carregar a nova cadeia. Confirme no firewall da Hostinger o acesso HTTPS e o SSH a partir do runner autorizado.
3. Crie o diretório `/opt/justina/releases` com escrita para o usuário de deploy. Configure uma chave SSH exclusiva para o workflow e acesso Docker para esse usuário. O acesso ao Docker Engine convencional equivale a privilégios de administrador no host. Verifique a chave pública do servidor pelo console autenticado da Hostinger antes de gravá-la em `known_hosts`.
4. No ambiente `production` do GitHub, configure as variáveis `VPS_HOST`, `VPS_USER` e, se necessário, `VPS_PORT`. Configure os segredos `VPS_SSH_KEY` e `VPS_KNOWN_HOSTS`, este com a linha completa para o host e porta configurados. O build usa `ubuntu-24.04` (x86-64) por padrão. Para uma VPS ARM64, defina a variável de repositório `VPS_BUILD_RUNNER=ubuntu-24.04-arm`. Se os pacotes GHCR já existirem, conceda ao repositório acesso pelos workflows em **Manage Actions access**.
5. Copie o [modelo de configuração](.env.production.example) para `/opt/justina/production.env` na VPS e preencha os valores reais. Mantenha o arquivo com modo `0600`, acessível ao usuário de deploy. O arquivo `images.env` de cada release é gerado pelo workflow.

### Configuração da aplicação

- Configure as duas conexões Npgsql para o PostgreSQL na VPS. Use credenciais separadas para a aplicação (`JUSTINA_DATABASE`) e para as migrações (`JUSTINA_MIGRATION_DATABASE`). No Docker, use o nome do contêiner PostgreSQL em uma rede compartilhada com os serviços que usam o banco. A porta 5432 deve ficar sem publicação no host.
- Configure a URL HTTPS da Storage API, incluindo `/storage/v1`, a chave privada aceita pelo gateway e o bucket de documentos. O job cria o bucket privado ou verifica a privacidade de um bucket existente. Revise no Supabase as políticas de `storage.objects` e `storage.buckets` para manter o acesso por padrão negado aos papéis `anon` e `authenticated`. Valide o acesso autorizado pela API e a negação de acesso direto a objetos com a chave pública. A aplicação atual lê `Storage:DocumentsBucket`; a configuração de artefatos adicionais deve acompanhar a implementação que os consumir.
- Configure SMTP com TLS, remetente e credenciais. O fluxo de reuniões sugeridas pelo parceiro usa Graph para criar somente o link Teams standalone e envia o convite iCalendar por SMTP; não conecta nem escreve em agendas individuais. Configure `SCHEDULING_TENANT_ID`, `SCHEDULING_CLIENT_ID`, `SCHEDULING_CLIENT_SECRET` e `SCHEDULING_ORGANIZER_USER_ID` para a aplicação de serviço, e `SCHEDULING_ORGANIZER_MAILBOX` com o mesmo endereço de `MAIL_FROM`. No app do Microsoft Entra, conceda `OnlineMeetings.ReadWrite.All` com consentimento de administrador e crie uma application access policy para o organizador. O ID é o object ID do usuário Entra. Veja a [API createOrGet](https://learn.microsoft.com/en-us/graph/api/onlinemeeting-createorget?view=graph-rest-1.0) e a [política de acesso à aplicação](https://learn.microsoft.com/en-us/graph/cloud-communication-online-meeting-application-access-policy). Preencha as chaves VAPID separadas por público quando o push for habilitado. Valide integrações e os respectivos gates em homologação conforme o quickstart da feature.
- Defina `DOCUMENT_CLASSIFIER_ROLE` com o papel interno aprovado para classificar documentos. A classificação fica bloqueada enquanto a variável estiver vazia. A configuração da API genérica de agenda permanece separada das reuniões sugeridas pelo parceiro.
- Forneça o certificado PFX e a senha de Data Protection, e uma chave HMAC de alta entropia para os códigos de parceiros. Preserve o volume `justina-production_data-protection-keys` e o PFX em backup protegido. O PFX deve ser legível pelo UID do usuário da imagem .NET dentro do contêiner. Restrinja o acesso no host com um diretório de segredos privado e conceda leitura ao UID do contêiner no arquivo. Preserve a chave HMAC e o PFX em novas versões.

## Primeiro teste privado

Depois de integrar o workflow à `main`, abra **Actions → Justina CI/CD → Run workflow**, selecione a branch `main` e marque `private_test`. A publicação de teste usa `/opt/justina/private-test.env`, banco e bucket de teste separados e mantém a autenticação própria da aplicação. Use dados fictícios durante o teste. Para atualizar automaticamente esse ambiente após cada merge, configure `DEPLOY_TARGET=private-test` no ambiente `production` do GitHub; sem essa variável, a implantação de produção continua sujeita ao gate T093.

O usuário inicial e o serviço de envio são os configurados no ambiente de teste. O Mailpit só escuta em `127.0.0.1:8025` na VPS quando for utilizado.

Para repetir apenas a implantação de imagens já validadas, execute **Deploy validated test release** na `main` e informe o ID de uma execução de `main` cujos jobs de testes e publicação foram aprovados e o SHA completo correspondente. O workflow verifica esses resultados e resolve os digests das imagens antes de atualizar o ambiente de teste, sem repetir as suítes. Faça backup do banco antes de uma migração e mantenha a release anterior para recuperação compatível com o schema.

Os dois modos usam as mesmas portas HTTPS. Antes da primeira publicação pública, pare os contêineres do projeto `justina-private-test` e configure o SMTP real em `/opt/justina/production.env`. O modo privado não altera os indicadores de prontidão da T093.

## Primeira publicação

Antes da liberação pública, a tarefa T093 exige evidência de restauração do PostgreSQL, dos arquivos do Storage e do key ring, além de limites numéricos aprovados para latência dos fluxos principais, download inicial e tempo de instalação das PWAs. Registre aqui os valores, método, ambiente e responsável pela aprovação quando houver evidência. Os limites e a restauração continuam pendentes.

1. Após registrar as evidências da T093 e aprovar a janela de implantação, defina a variável `PRODUCTION_READINESS_CONFIRMED=true` no ambiente `production` do GitHub. O próximo merge na `main` executa testes, publica as imagens e implanta a release. Enquanto a variável estiver ausente ou com outro valor, a etapa de deploy interrompe a execução antes da conexão SSH. Para disparar manualmente na `main`, use **Run workflow** com `production_readiness_confirmed` após confirmar as mesmas condições.
2. O script serializa a implantação no host. Ele baixa as imagens e provisiona o bucket antes de parar a API e o worker. Em seguida, executa `--migrate` e inicia os serviços. Planeje uma janela de indisponibilidade para a migração e a troca dos contêineres.
3. O deploy só registra a versão em `/opt/justina/current` depois que, a partir da VPS, os domínios passam nas verificações HTTPS do service worker e do endpoint CSRF. O processo também verifica se o contêiner do worker está em execução sem reinícios. Em uma rede externa, valide DNS, HTTPS e a instalação das duas PWAs. Execute os cenários de login, e-mail, autorização e documentos do quickstart.

Em uma base nova, configure `BOOTSTRAP_ADMIN_EMAIL` com o endereço autorizado e rode uma vez no servidor após o primeiro deploy:

```bash
cd /opt/justina/current
docker compose --env-file /opt/justina/production.env --env-file images.env \
  -f compose.yml run --rm --no-deps --pull never bootstrap-admin
```

O worker envia a ativação pelo SMTP de produção. Para emitir novamente um convite expirado à mesma identidade, acrescente `--resend-bootstrap-admin` após o nome do serviço.

## Recuperar uma implantação

`/opt/justina/current` aponta para a última release validada. Se a implantação falhar na migração, a API e o worker ficam parados para diagnóstico. Se falhar depois da migração, a versão pode ter chegado a subir. Verifique o estado efetivo do Compose e compare os digests com o manifesto da release. A versão anterior só pode ser restaurada se for compatível com o schema e os dados pós-migração.

Para reaplicar uma versão compatível já disponível no Docker local, aponte para seu diretório em `/opt/justina/releases`:

```bash
bash /opt/justina/releases/<run-id>-<attempt>/deploy.sh rollback
```

O rollback recria os serviços, testa as duas origens e atualiza `current`. Ele usa o schema existente. Se for necessário restaurar dados, siga o procedimento de restauração validado e coordene PostgreSQL, Storage e key ring com a mesma versão. Preserve imagens recentes no host e os digests correspondentes no GHCR durante a janela de recuperação.
