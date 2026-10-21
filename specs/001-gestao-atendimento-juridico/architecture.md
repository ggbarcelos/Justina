# Arquitetura da feature 001 — atendimento comercial e jurídico

**Fonte funcional**: [spec.md](spec.md) · **Plano**: [plan.md](plan.md) · **Constituição**: [../../.specify/memory/constitution.md](../../.specify/memory/constitution.md) · **Convenção global**: `/Users/banana/.codex/memories/vertical-slice-conventions.md`.

## Alcance e fronteiras

US1–US5 e US9 compõem a entrega inicial. US6 (análise e parecer), US7 (contratação) e US8 (execução) têm limites previstos, sem endpoint operacional prematuro. A arquitetura agrupa casos de uso por fatias, atravessando UI/API/aplicação/persistência, mas preserva cada runtime e nível de confiança.

```text
Browser dashboard (Blazor WASM)      Browser parceiros (Blazor WASM)
       | /api mesma origem                   | /api mesma origem
       +------------- proxy HTTPS ----------+
                         |
                Justina.Api / Minimal API       Justina.Worker
                 endpoint -> handler direto    intenções/retries
                         \                     /
                         domínio + EF Core + adaptadores
            /        |         |         \
       PostgreSQL  Storage   Graph/Teams    IA
       Supabase    Supabase   Outlook       servidor
```

O cliente só conhece DTOs e endpoints. Componentes Blazor não contêm invariantes, `DbContext`, SQL, chave de Storage ou segredo de terceiros. Endpoint autentica, valida sintaxe/DTO e delega; handler valida autorização de recurso, executa regra de domínio/aplicação, persiste e solicita efeitos externos. Erros retornam `ProblemDetails` sem detalhes internos. Um mediador não é necessário: cada endpoint conhece seu único handler e não há pipeline de despacho compartilhado que justifique biblioteca adicional.

## Fatias e propriedade

| Fase/fatia | Entrada e handler direto | Dados próprios e efeitos |
| --- | --- | --- |
| Inicial — Access | `Access/*` para parceiro, usuário, concessão, bloqueio, catálogo e modelos | Núcleo AdminCore genérico; catálogo do hospedeiro distingue cada ação de IA e o adaptador persiste suas concessões; modelos têm conteúdo/aplicabilidade versionados, aprovação imutável e desativação para novas seleções; evento de versão de autorização limpa resumos PWA na próxima conexão |
| Inicial — Leads | `Leads/Register`, `Assign`, `List`, `Get`; handler por verbo/caso | Lead, atendimento, histórico e regra manual/rodízio; aviso após atribuição |
| Inicial — ClientAccess | `ClientAccess/Issue`, `Redeem` | Token opaco com hash, validade, etapa e atendimento; e-mail de uso único por etapa; sem uso offline |
| Inicial — Scheduling | `Scheduling/Options`, `Confirm`, `Reschedule` | `getSchedule` para opções; evento Outlook online Teams como fonte de convite/link, `transactionId` para criação idempotente e histórico de reagendamento |
| Inicial — Meetings/Minutes | `Meetings/RecordOccurrence`, `RecordContentAuthorization`, `RevokeContentAuthorization`, `AttachContent`; `Minutes/Generate`, `SaveManual`, `Confirm` | Autorização versionada por ator/papel verificado, reunião, fonte e finalidade; transcrição somente se realmente produzida e acessível por Graph; IA apenas com autorização vigente e permissão da ação; versões e trilha de auditoria |
| Inicial — PreContracts | `PreContracts/Generate` no worker e `Resume` na API | Intenção única por versão confirmada da ata; permissão própria da ação de IA, seleção de modelo ativo/aprovado, escolha humana quando ambígua e retomada sem duplicar minuta; estado final: `generated` |
| Inicial — Documents | `Documents/GenerateChecklist`, `AdjustChecklist`, `SendChecklist`, `Upload`, `Classify`, `List`, `Download` | Lista `draft` interna; envio publica revisão `sent` e intenção de aviso na mesma transação; itens/metadados EF, PDF em Storage privado, sem suficiência automática |
| Inicial — Notifications | `Notifications/Preferences`, handlers de envio/retry | Push/Teams/calendário e estado de entrega; falha não muda pendência de negócio |
| Inicial — OfflineSummaries | `OfflineSummaries/GetAuthorized` | DTO mínimo e versão de autorização; consentimento e conteúdo cifrado ficam no navegador, sem coleção de documentos |
| Evolução 1 — LegalReview | Futuros handlers de suficiência, extração, parecer e aprovação | Extração exige permissão própria da ação de IA e conferência jurídica; não incluído na API inicial |
| Evolução 2 — Proposal/Signing | Futuros handlers de resposta, contrato final, Clicksign, assinaturas e caso | Só depois do parecer aprovado; não incluído na API inicial |
| Evolução 3 — Execution | Futuros handlers de tarefas e indicadores | Só após caso aberto; não incluído na API inicial |

Cada fatia concentra DTO, validação e handler; consultas EF específicas permanecem na fatia ou em sua persistência interna. Entidades agregadas podem ser compartilhadas como domínio estável, sem chamada de handler de outra fatia. `DbContext` é injetado no handler ou adaptador; nunca em endpoint ou componente. Transações locais abrangem mudanças do banco; efeitos Graph/Storage/push usam intenção persistida, idempotência e reconciliação, pois transação distribuída não está disponível.

`Justina.Worker` executa intenções externas persistidas e tentativas de notificação usando os casos de uso e adaptadores do hospedeiro, sem expor HTTP nem duplicar regra de negócio. O projeto worker referencia o assembly `Justina.Api` para reutilizar essas fatias e sua configuração de infraestrutura sem iniciar o host HTTP; a API não referencia o worker. A intenção guarda referências ao ator, ação e recurso, sem conteúdo jurídico no payload; a permissão e a autorização de uso são revalidadas antes do efeito externo. Seleção de trabalho, marcação de tentativa, idempotência, repetição com limite e registro de falha precisam sobreviver ao reinício do processo. API e worker compartilham a persistência do hospedeiro; o Compose local e remoto iniciam ambos e o teste de integração reinicia o worker com trabalho pendente para verificar processamento sem duplicação.

O adaptador Graph da agenda usa permissão de aplicação aprovada para o calendário do organizador. Revalida disponibilidade imediatamente antes de criar o `event` com `isOnlineMeeting=true` e `onlineMeetingProvider=teamsForBusiness`; guarda `event.id` e `event.onlineMeeting.joinUrl`. A chave idempotente interna corresponde ao `event.transactionId` e a reconciliação consulta o evento quando a resposta do Graph é incerta. Ler transcrições é uma capacidade separada: confirmar a autorização vigente para reunião, fonte e finalidade, localizar o `onlineMeeting` pelo link, comprovar permissão de transcrição e política de acesso ao organizador, verificar que o artefato existe e registrar sua origem. O handler revalida a permissão da ação de IA antes de solicitar processamento; o worker revalida permissão e autorização imediatamente antes de enviar conteúdo à IA, inclusive se a intenção foi criada antes da revogação. Papéis que autorizam e destino de artefatos já derivados após revogação dependem de política aprovada pelo escritório: até sua aprovação, a geração automática fica desabilitada e a ata manual permanece disponível. O contrato de Graph é validado em tenant de teste antes de habilitar a geração automática em produção. [Graph calendário e Teams](https://learn.microsoft.com/graph/outlook-calendar-online-meetings) · [Transcrições](https://learn.microsoft.com/graph/api/onlinemeeting-list-transcripts?view=graph-rest-1.0).

## Confirmação da ata e geração do pré-contrato

O handler `Minutes/Confirm` confirma a versão da ata e, quando houver avanço para proposta, grava uma `ExternalOperation` de geração de pré-contrato na mesma transação. A unicidade por atendimento e versão confirmada evita intenções e minutas duplicadas em repetição ou concorrência. Sem avanço, o estado é `not_requested` e nenhuma intenção de geração é criada. Serviço/tipo ausentes, falta de permissão ou outra pré-condição bloqueada mantêm a ata confirmada e a geração `pending`, com motivo autorizado visível, sem envio indevido à IA.

O worker resolve a intenção para `PreContracts/Generate` sem chamada direta do handler de Minutes para o handler de outra fatia. Reaproveita o mecanismo persistido de T011, sem nova biblioteca de mensageria ou mediador. O caso de uso de pré-contrato revalida ator, recurso e permissão da ação imediatamente antes da IA e verifica modelo ativo, versão aprovada, compatibilidade e dados confirmados antes de gerar. Uma escolha ambígua permanece pendente; `PreContracts/Resume`, exposto por `PreContractEndpoints.cs`, registra a escolha/motivo autorizado ou retoma a operação após corrigir a pré-condição. Repetir uma operação concluída retorna a minuta existente. Cada nova versão confirmada da ata tem sua própria identidade de operação.

`preContractState` (`not_requested`, `pending`, `processing`, `generated`) descreve o processamento e não altera o estado de confirmação da ata nem confere aprovação jurídica à minuta. O detalhe do atendimento fornece esse estado e o motivo permitido. `minutes/confirm` responde 200 pela confirmação; a retomada responde 202 enquanto pendente e 200 quando já existe minuta. Falha de integração mantém pendência e evidência, com reautorização em nova tentativa.

## Publicação da lista documental

`Documents/GenerateChecklist` cria `CaseChecklist` em `draft`, vinculado ao atendimento e consultável somente por usuário interno autorizado; `AdjustChecklist` altera apenas rascunho com revisão esperada, autoria e motivo. `SendChecklist` publica a revisão como `sent`, registra `sentAt`/`sentBy` e uma intenção única de aviso na mesma transação. Consultas do parceiro expõem somente a revisão enviada e preservam o acesso autorizado aos PDFs iniciais. O estado de publicação é independente dos estados `pending/received` dos itens.

A revisão enviada é preservada. Repetir o mesmo envio, após reautorizar o recurso, reutiliza a publicação e a intenção de aviso; envio concorrente com revisão desatualizada ou chave reutilizada com dados diferentes resulta em 409. O handler de notificação recebe referência à revisão enviada; `pending/delivered/failed` descreve o aviso, e uma falha de canal não reverte a publicação nem faz o item parecer atendido.

## Núcleo reutilizável de administração

`Justina.AdminCore` define `User`, `PartnerScope` genérico, `PermissionGrant`, contratos `ModuleCatalog`, `AuthorizationPolicy`, `IdentityAdapter` e `AdministrationStore`, além de invariantes como concessão não exceder escopo do parceiro. Não conhece nomes de módulos do Justina, EF Core, Supabase, Teams ou aparência Bootstrap. O host registra o catálogo e políticas Justina, inclusive os identificadores das ações de IA, implementa armazenamento EF e integra autenticação. Os componentes administrativos sem regra de negócio vivem em `Justina.Ui.Shared` e recebem do hospedeiro contratos de interação e tokens/recursos visuais, sem chamar endpoints exclusivos do Justina. A PWA interna e uma aplicação de referência com catálogo, persistência e tema próprios renderizam os mesmos componentes. Teste de navegador na referência comprova aplicação dos tokens e componentes do outro host sem alterar o núcleo ou duplicar a interface.

## Dados, tenancy e autorização

PostgreSQL é a fonte de verdade. A tabela de atendimento referencia parceiro, responsável, etapa e versão de estado; referências a PDF apontam a bucket/chave privada aleatória, nunca URL pública. A autorização combina sessão, ação, parceiro, vínculo ao atendimento e estado do usuário, avaliada em cada consulta/comando/download; filtro por parceiro é aplicado na consulta e rechecado no recurso. Retornar 404 para recurso de outro parceiro quando revelar existência for risco; 403 para ação conhecida sem permissão. Nenhuma confiança em filtro apenas na UI. Acesso temporário do cliente limita etapa e atendimento, com token armazenado apenas como hash. Versionar concessões para invalidar resumos offline na próxima sincronização.

O acesso da API ao Storage usa secret key de servidor e bucket privado por ambiente. Como essa chave ignora RLS, a API reautoriza cada recurso; não emitir URL assinada de documento sensível. Bucket e políticas são provisionados fora da PWA por scripts versionados/infra de implantação; política default deny. O fluxo de upload valida tipo PDF, tamanho configurado, autorização e vínculo; grava objeto com chave opaca e depois metadados. Falha parcial deixa item em reconciliação e limpeza de órfãos, sem declarar documento recebido. Download reautoriza antes de buscar bytes e retorna `no-store`. Migrações EF alteram só o schema do Justina, nunca tabelas `storage` geridas pelo Supabase; migração remota usa credencial e conexão direta separadas da API.

## PWA, UX e dados no dispositivo

Origens, manifestos e service workers separados isolam os dois públicos. Ambos seguem navegação sem dependência de cor: textos para etapa/estado/pendências, estados carregando/erro/sucesso, operação por teclado sem armadilhas, foco visível, controles e erros identificáveis por leitor de tela, alvo de toque adequado e comportamento responsivo Bootstrap. O dashboard prioriza fila, filtros, pendências e detalhes em desktop; a área parceira prioriza atendimentos, itens pendentes e ação de envio em uma coluna móvel. SC-013 verifica os fluxos essenciais de cada público em desktop e móvel compatíveis. Não renderizar conteúdo jurídico em notificação push.

O service worker publicado usa allowlist de shell estático com hash e uma tela offline genérica, com bypass explícito de API, auth e downloads, inclusive navegações que não podem cair no fallback `index.html`. `GET /api` não é cacheado. Cada publicação inspeciona o manifesto de assets gerado e registra o worker com `updateViaCache: 'none'`. Dados opcionais usam IndexedDB criptografado por usuário/origem/dispositivo, opt-in desativado inicialmente, segredo local não persistido, expiração absoluta de 24 h e exclusão em revogação local/logout/troca de conta. Após reconexão, `GetAuthorized` fornece versão de autorização e lista de aliases locais estáveis; o servidor resolve cada alias para o atendimento autorizado, e a PWA trava a exibição até limpar dados atingidos. Nenhum ID ou referência do atendimento no servidor é persistido offline. Um dispositivo sem rede não recebe revogação remota: expira localmente. Nenhuma mutação offline é enfileirada. Falha de storage ou segredo local perdido resulta em limpeza e nova sincronização online. Segredos de login e tokens nunca são mantidos nessa base. A API anuncia versão mínima de cliente para bloquear comandos de bundles antigos após atualização incompatível.

## Falhas, repetição e observabilidade

- Repetir confirmação de horário somente com chave idempotente por tentativa; buscar evento externo em caso de timeout antes de decidir o estado. Conflito de disponibilidade gera 409 e novas opções.
- Processamento de ata exige autorização vigente para reunião, fonte e finalidade, concedida por papel habilitado em política aprovada, além da permissão da ação de IA; indisponibilidade ou revogação deixa pendência e permite ata manual. Resposta de IA nunca confirma dado.
- A proteção CSRF valida token explicitamente antes de qualquer handler de comando com cookie, inclusive JSON e `DELETE`; o endpoint de obtenção do token funciona antes do login e o token é renovado quando a sessão é criada. `SameSite` e a proteção automática de .NET 11 não substituem essa validação.
- Geração de pré-contrato mantém vínculo ao modelo e campos confirmados; tentativa duplicada não cria versões indistinguíveis.
- Upload usa checksum, chave opaca e estado transitório; resposta 201 apenas após objeto e vínculo persistidos. Erros não incluem nome/conteúdo do arquivo.
- Notificações guardam tentativa, canal e falha; payload mínimo sem dado sensível. Logs estruturados usam correlação, ID opaco e códigos, sem nomes, ata, PDF, token ou segredo.
- Migrações EF são job separado por ambiente; aplicação só inicia após schema compatível. Credenciais, bancos, buckets e seeds de teste isolados. Backups e restore de PostgreSQL e Storage precisam ser validados antes da produção.

## Contratos, testes e decisões

Ver [contracts/access.md](contracts/access.md), [contracts/initial-api.md](contracts/initial-api.md), [contracts/pwa.md](contracts/pwa.md) e [contracts/future-boundaries.md](contracts/future-boundaries.md). Cada rota/verbo recebe teste de integração com pipeline real; invariantes têm testes xUnit; EF roda sobre PostgreSQL; Storage é exercitado contra Supabase local separado da produção; browser testa as duas PWAs instaladas, offline, cache, consentimento, limpeza e SC-013. A integração do AdminCore e da mesma UI administrativa com host de referência comprova portabilidade e aderência visual. [quickstart.md](quickstart.md) especifica o fluxo previsto.

As alternativas e motivos constam de [research.md](research.md). Revisar esta arquitetura se o escritório rejeitar a janela offline de 24 h, se a captura de conteúdo do Teams exigir outro produto/licenciamento ou se métricas mostrarem inviabilidade do bundle WASM nos dispositivos alvo.
