# Plano de implementação: gestão do atendimento comercial e jurídico

**Branch**: `feature/gestao-atendimento-juridico` | **Data**: 2026-10-21 | **Spec**: [spec.md](spec.md)

**Entrada**: [spec.md](spec.md), incluindo as decisões de 2026-10-21 e a decisão de 2026-11-23 para reuniões sugeridas por parceiro: equipe interna e parceiros comerciais autenticados; parceiro obrigatório desde o cadastro; cliente final sem conta, cadastro autônomo, portal ou acesso temporário; administrador encaminha ao comercial participante, que confirma uma opção após colar o link HTTPS criado no Teams; todos os e-mails usam o remetente global `controladoria@advgoulart.com.br`; nenhuma agenda é conectada, consultada ou escrita por esse fluxo. Pesquisa e desenho concluídos; a decomposição foi reconciliada em [tasks.md](tasks.md), preservando IDs e histórico e replanejando a composição da Sprint 01 sem comprovar implementação.

## Resumo

Implementar por etapas um sistema web em .NET 11, Minimal API, EF Core e PostgreSQL, com duas PWAs Blazor WebAssembly instaláveis: dashboard interno desktop e área móvel de parceiros. A API é a única fronteira de acesso a dados, arquivos e integrações. O núcleo reutilizável de administração contém parceiros, contatos, níveis reutilizáveis e regras genéricas; o hospedeiro Justina fornece catálogo, políticas, persistência e identidade visual. A equipe interna cadastra parceiro PF/PJ e seus contatos individuais com nível e ajustes de acesso antes da ativação. Contatos parceiros usam código individual por e-mail, de uso único e válido por dez minutos, tanto no primeiro quanto nos próximos acessos; a equipe interna mantém a autenticação por senha separada. A entrega inicial cobre US1–US5 e US9; US6, US7 e US8 continuam nas evoluções 1, 2 e 3. Todo atendimento tem `PartnerId` obrigatório e `CreatedByUserId` distinto; registros internos em nome do parceiro preservam a autoria. Administradores encaminham pedidos de reunião ao comercial participante, que confirma uma opção no Justina e cola o link HTTPS criado no Teams; convites são enviados por e-mail com o remetente global aprovado. Nenhuma agenda individual é conectada, consultada ou escrita por esse fluxo. Horários combinados por outros meios permanecem registráveis por usuários autorizados. Microsoft Graph permanece separado para a API genérica de agenda e outros usos explicitamente definidos.

## Contexto técnico

| Campo | Decisão |
| --- | --- |
| Linguagem/versão | C# / .NET 11, SDK 11.0.100 e pacotes compatíveis fixados; solução `Justina.slnx` |
| Dependências primárias | ASP.NET Core Identity e Minimal API, Blazor WebAssembly, Bootstrap, EF Core/Npgsql e xUnit; Identity/password é usada pela equipe interna, enquanto contatos parceiros usam códigos enviados por e-mail no serviço de identidade do hospedeiro; MailKit para SMTP e Lib.Net.Http.WebPush para VAPID/criptografia Web Push, isolados em adaptadores do hospedeiro; JavaScript restrito às APIs de navegador exigidas pela PWA, incluindo service worker, PushManager, Web Crypto e IndexedDB; Microsoft Graph para a API genérica de agenda e transcrições quando disponíveis; links de reunião sugerida são criados manualmente no Teams pelo comercial |
| Dados | PostgreSQL por ambiente; arquivos em Supabase Storage privado em homologação/produção; stack Supabase local em Docker para desenvolvimento/teste; Identity em schema próprio da aplicação, sem Supabase Auth; Mailpit captura e-mail apenas em dev/test; mensagens de convite ficam criptografadas na outbox até aceitação SMTP |
| Testes | xUnit unitário, integração HTTP por rota/verbo com PostgreSQL real, contrato/storage contra Supabase local isolado, testes de interação PWA em navegador desktop/móvel e verificação da UI administrativa no host de referência, OTP de parceiro por SMTP/Mailpit, ativação/senha apenas para equipe interna, sessões revogáveis, concorrência da API genérica de agenda em teste separado, convites SMTP/iCalendar e push nas duas origens com gate móvel físico |
| Plataforma | Contêineres Linux em host Docker; navegador moderno com HTTPS em implantação remota e `localhost` no desenvolvimento |
| Tipo | Aplicação web com duas PWAs cliente, API, processo servidor de integrações/trabalhos e infraestrutura por ambiente |
| Metas | Homologar os SCs da spec; registrar latência dos fluxos principais, tamanho do download WASM e tempo de instalação como baselines diagnósticos. Limites numéricos de aprovação devem ser aprovados e registrados antes da produção em T093; a coleta de T094, por si só, não define aprovação |
| Restrições | Nenhum segredo no cliente; API autenticada sempre online; sem fila de mutações offline; cache apenas de shell estático; resumos locais opcionais e expirados em 24 h |
| Escala | Dimensionamento de usuários, PDFs, storage e host pendentes de medição; não bloqueiam o desenho inicial |

## Verificação da constituição

| Princípio | Gate antes da pesquisa | Verificação após o desenho |
| --- | --- | --- |
| I–II Vertical Slice e fronteiras | Fatias por caso de uso, endpoint chama handler diretamente | `architecture.md` define entrada, handler, domínio, EF e UI/API; sem mediador |
| III Persistência | EF Core isolado, sem repositório genérico | Infra do hospedeiro fornece Npgsql e storage; clientes não acessam provedores |
| IV HTTP | DTOs, validação e erros explícitos | Contratos de acesso, agenda e notificações definem CSRF, 400/401/403/404/409/429/5xx; 202 é intenção aceita, não agendamento confirmado nem aviso recebido; ator e escopo vêm da sessão |
| V Testes | xUnit, PostgreSQL e Storage reais isolados | `quickstart.md` exige suíte Docker e testes de integração local Supabase |
| VI Simplicidade | Separação por confiança/runtime somente | Núcleo reutilizável e dois clientes têm justificativa; sem CQRS obrigatório; Identity evita hashing próprio, MailKit fornece SMTP moderno e Lib.Net.Http.WebPush evita implementar VAPID/criptografia; versões e transitivas serão fixadas e verificadas antes do primeiro build |
| VII Segurança/UX | Dados sensíveis fora de cliente persistente | Autorização de conteúdo registrada por ator/papel/escopo, consentimento local, TTL, limpeza e critérios de acessibilidade de FR-044/SC-013 |
| VIII Rastreabilidade | Artefatos vinculados à spec | Matriz abaixo e contratos por fase; nomes de código em inglês |
| IX Núcleo portátil | Justina depende do núcleo, nunca o inverso | Adaptadores de host para módulos, políticas, EF, storage e tema; a mesma UI administrativa compartilhada deve ser renderizada e verificada em host de referência com identidade própria |

**Resultado dos gates**: desenho coerente com a constituição, sem violação deliberada. A geração automática da ata permanece bloqueada até o escritório aprovar os papéis autorizadores e o tratamento de artefatos derivados após revogação; a ata manual continua disponível. Outras dependências externas e decisões operacionais estão em `research.md`.

## Entregas e dependências

| Fase | Capacidades e prova de aceite | Dependências |
| --- | --- | --- |
| Inicial | US1–US5, US9; FR-001–FR-030, FR-043–FR-063; SC-001–SC-006, SC-010–SC-015. Pré-contrato apenas **gerado**; documento apenas **recebido/pendente** | Acessos, templates/listas aprovados, SMTP global com remetente `controladoria@advgoulart.com.br`; o comercial fornece o link HTTPS criado no Teams; a API genérica de agenda mantém configuração separada; transcrição somente se política, permissão, produção do artefato e autorização de uso permitirem, com ata manual nos demais casos; papéis de autorização e destino de artefatos derivados após revogação aprovados antes da geração automática; IA configurada, Supabase e Docker |
| Evolução 1 | US6; FR-031–FR-034; SC-007/SC-009. Suficiência, extração e parecer aprovado | Dados/documentos da inicial; critérios jurídicos e modelos aprovados |
| Evolução 2 | US7; FR-035–FR-040; SC-008. Proposta, contrato final, Clicksign e abertura do caso | Parecer aprovado da evolução 1; signatários e completude definidos |
| Evolução 3 | US8; FR-041–FR-042. Execução e indicadores | Caso aberto da evolução 2; processos financeiro/controladoria definidos |

Na entrega inicial, a lista documental tem rascunho interno e envio explícito da revisão ao parceiro; somente o envio publica a lista e persiste o aviso. A confirmação da ata dispara a geração do pré-contrato por intenção durável no worker, com andamento, bloqueios e retomada idempotente, sem chamada direta entre handlers de fatias distintas. Administração cobre criação de versões e desativação de modelos, preservando versões aprovadas. Os contratos e as tarefas correspondentes estão em [contracts/initial-api.md](contracts/initial-api.md), [architecture.md](architecture.md) e [tasks.md](tasks.md).

## Estrutura projetada

```text
Justina.slnx
src/
  Justina.Api/                 # host HTTP, DI, auth, endpoints por fatia
    Features/{Access,Leads,Scheduling,Meetings,Minutes,PreContracts,Documents,Notifications,OfflineSummaries}/
    Infrastructure/{Identity,Persistence,Storage,Microsoft365,Ai,Messaging}/
  Justina.Worker/              # processo servidor de intenções externas e repetição de avisos
  Justina.AdminCore/           # administração portátil: contratos, regras, casos de uso
  Justina.Dashboard.Client/    # PWA interna Blazor WASM e Bootstrap
  Justina.Partner.Client/      # PWA parceira Blazor WASM e Bootstrap
  Justina.Ui.Shared/           # componentes administrativos reutilizados no Justina e host de referência, sem regra de negócio
tests/
  Justina.UnitTests/
  Justina.Api.IntegrationTests/
  Justina.AdminCore.ReferenceHostTests/
  Justina.Pwa.BrowserTests/
deploy/
  local/                       # Compose e configuração Supabase local
  remote/                      # Compose, proxy, variáveis e procedimentos do host
```

**Decisão estrutural**: projetos distintos para as duas origens PWA separam cache, instalação e dados por público. `Justina.Api` contém fatias de negócio e adaptadores do hospedeiro; `Justina.Worker` executa intenções externas persistidas e repetição de avisos, chamando casos de uso compartilhados sem passar por endpoints HTTP. O processo separado permite reinício e escala próprios dos trabalhos assíncronos, sem criar uma camada de negócio duplicada. O núcleo portátil não referencia Justina, EF, Supabase ou Bootstrap. `Justina.Ui.Shared` tem reuso concreto: expõe a mesma UI administrativa aos dois hospedeiros, lendo tokens e componentes visuais fornecidos por cada um, sem regra de negócio nem dependência inversa do núcleo. Consultar [architecture.md](architecture.md) para propriedade de dados e fluxos.

## Pesquisa e desenho

- Fase 0 revisada com fontes primárias Microsoft, PostgreSQL, Web Push e repositórios dos adaptadores em [research.md](research.md): identidade, coordenação de agenda e notificações, além das decisões preservadas de PWA e Supabase.
- Fase 1 concluída em [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md) e [architecture.md](architecture.md).
- Fase 2 reconciliada em [tasks.md](tasks.md). A composição da Sprint 01 e o histórico da decomposição estão detalhados em “Reconciliação aplicada à decomposição”.

## Riscos, dependências e esclarecimentos necessários

1. **Link Teams e conteúdo da reunião**: para sugestões do parceiro, o comercial cria o link no Teams e o Justina valida/persiste o link HTTPS informado; esse fluxo não chama o Graph para criar reunião ou consultar calendário. A API genérica de agenda permanece separada e pode criar eventos segundo seu próprio contrato. A leitura de transcrições exige permissão e política próprias, artefato efetivamente produzido e autorização vigente para reunião, fonte e finalidade. O escritório deve aprovar papéis autorizadores e tratamento dos artefatos derivados após revogação antes de habilitar a ata automática; ausência, revogação ou falha mantém a ata manual de FR-018. A integração não simula transcrição.
2. **Modelos e documentos**: negócio precisa aprovar modelos, listas, critérios de compatibilidade e participantes; ausência bloqueia geração/envio correspondente, não todo o produto.
3. **Retenção**: dados jurídicos no servidor seguem FR-043 até política futura. A ausência de uma política definida não bloqueia a produção inicial; T091/T094 verificam os controles provisórios. A revisão do responsável por segurança documenta o risco sem criar um gate adicional de publicação.
4. **Revogação offline**: nenhuma PWA pode apagar remotamente um dispositivo desconectado. O risco residual dura no máximo a validade local e exige comunicação transparente ao usuário.
5. **Versões .NET 11 RC2/Supabase local**: fixar tags/digests e matriz de compatibilidade no momento da implementação; estabelecer gate para atualizar SDK/runtime/pacotes à versão estável de .NET 11 antes da produção, com build/testes completos, e versionar o recorte do Compose Supabase. A [documentação do .NET 11](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/overview) ainda o identifica como prévia em 2026-10-20.
6. **Push, SMTP e Teams**: endpoints e inscrições têm ciclo definido em `contracts/notifications.md`; SMTP requer remetente/TLS e segredos por ambiente. Eventos de negócio e frequência de lembretes dependem da configuração aprovada. Aceitação pelo provedor não prova entrega ao dispositivo; falhas conservam pendências.

## Rastreabilidade

| Evidência | Critérios relacionados | Artefato de desenho |
| --- | --- | --- |
| Administração e segregação | US1, FR-001–FR-008, FR-051–FR-054, FR-063, SC-005, SC-014/SC-015; autorização por ação de IA e UI no host de referência | architecture.md; contracts/access.md; quickstart.md |
| Lead/agendamento | US2–US3, FR-009–FR-016, SC-001–SC-003 | data-model.md; contracts/initial-api.md |
| Ata e pré-contrato | US4, FR-017–FR-023, SC-004 | architecture.md; contracts/initial-api.md |
| Documentos/pendências | US5, FR-024–FR-030, SC-006 | data-model.md; contracts/initial-api.md |
| Retenção | FR-043, SC-010 | architecture.md; quickstart.md |
| PWAs e dados locais | US9, FR-044–FR-050, SC-011–SC-013 | research.md; architecture.md; contracts/pwa.md; quickstart.md |
| Evoluções | US6–US8, FR-031–FR-042, SC-007–SC-009 | architecture.md; contracts/future-boundaries.md |

## Decisões consolidadas de 2026-10-21

- **Identidade e acesso**: o administrador cadastra parceiro PF/PJ e seus contatos. Cada contato recebe um nível reutilizável, ajustes de recursos/ações dentro do teto do parceiro, escolha de menus e prévia simples antes de salvar; sem acesso configurado não é ativado. Contatos parceiros entram pelo link para a página e pelo código de e-mail de uso único válido por dez minutos em qualquer acesso, sem senha administrada pelo escritório. A equipe interna mantém autenticação por senha/Identity e ativação interna separadas. Sessões são revogáveis no servidor e menus não concedem autorização. O job `bootstrap-admin` cria somente o primeiro administrador pelo fluxo interno; não há senha padrão nem cadastro público. [Contrato de acesso](contracts/access.md), [modelo](data-model.md) e [arquitetura](architecture.md).
- **Agenda**: `OrganizerSchedule` canônico serializa admissões por organizador em transações curtas PostgreSQL; `MeetingReservation` conserva intervalos enquanto Graph está pendente ou incerto. Nenhum lock de memória nem transação de banco aberta durante Graph. [Contrato de agenda](contracts/scheduling.md).
- **Push**: inscrição por usuário, origem e instalação; gesto explícito, VAPID por área/ambiente, recebimento no service worker e clique reautorizado. Retries são persistidos no worker; códigos 201 do serviço significam `accepted`. [Contrato de notificações](contracts/notifications.md).
- **Fronteiras**: cliente final permanece dado do atendimento e participante externo de Teams/Clicksign. Nenhuma entidade de concessão, rota, página ou credencial de acesso desse cliente faz parte do desenho.

## Reconciliação aplicada à decomposição

| Recorte existente | Resultado em tasks |
| --- | --- |
| T001–T025 / US1 | A Sprint 01 mantém T001–T004, T006–T007, T010–T011, T013 e o host habilitador T016. US1 (#3) e T005, T008–T009, T012, T014–T015 e T017–T025 estão no Product Backlog por dependências não atendidas; T098–T105 cobrem identidade real e T120 homologa SC-014/SC-015 após T025/T105. |
| T026–T034 / US2 | Parceiro obrigatório e autoria distintos detalhados; T027/T030/T031 canceladas, com IDs e issues preservados e sem conclusão fictícia |
| T035–T042 / US3 | T106–T111 detalham reserva/operação, locks, consulta por ID, teste simultâneo e painel parceiro; T040 cancelada como página do cliente final |
| T060–T068 / US9 e T092 | T112–T119 cobrem permissão/inscrição/recebimento/clique nas duas origens, logout e falhas; T092 movida para infraestrutura anterior ao aceite dos avisos, sem depender da conclusão de US2–US5/US9 |
| T076–T084 / US7 | Resposta externa registrada por usuário autenticado, com autoria/momento/versão; T079/T084 conservam IDs e caso de uso, com painéis autorizados e sem página do cliente final |

A reconciliação consultou issues em todos os estados e preservou IDs, URLs, vínculos e o calendário/iteração da Sprint 01. Diante das dependências sem capacidade estimada, a sprint agora mantém T001–T004, T006–T007, T010–T011, T013 e T016; US1 (#3) e 15 tarefas bloqueadas foram movidas ao Product Backlog, sem atribuição de sprint futura. T027/T030/T031/T040 ficam no histórico como canceladas, nunca concluídas. T014–T025 cobrem parceiro PF/PJ, contatos, configuração de acesso, prévia e autorização; T098–T105 distinguem autenticação interna por senha do OTP dos parceiros; T120 mede usabilidade SC-014/SC-015 após T025/T105. T106–T111 detalham a API genérica de agenda, separada das reuniões sugeridas pelo parceiro; T112–T119, inscrições e ciclo push. T092 antecede avisos/aceite de US2–US5 sem depender da conclusão dessas histórias ou de US9. Não houve implementação, build ou homologação funcional nesta fase.

### Evolução de autenticação e níveis administrativos (2026-12-09)

Aplicar as migrações de bootstrap do superadmin e escopo do código antes de atualizar API e worker. Exercitar os fluxos conforme [quickstart.md](quickstart.md) e os limites em [architecture.md](architecture.md).
