# Especificação funcional: Gestão do atendimento comercial e jurídico

**Feature Branch**: `feature/gestao-atendimento-juridico`

**Created**: 2026-10-20

**Status**: Rascunho validado para planejamento
**Input**: Descrição funcional do Justina fornecida pelo usuário no anexo desta solicitação.

## User Scenarios & Testing *(mandatory)*

### Contexto e limites

O Justina acompanha o atendimento da entrada do lead à abertura do caso jurídico após a assinatura do contrato. O comercial conduz a oportunidade e a reunião; o jurídico decide sobre parecer e contrato; o parceiro fornece documentos e acompanha os atendimentos aos quais tem acesso; o cliente escolhe horário e responde à proposta; os signatários assinam a versão final; o administrador governa acessos e parâmetros. A operação usa uma experiência móvel, o parceiro usa um portal web que pode funcionar como PWA, e o administrador dispõe de área própria.

As **quatro etapas do atendimento** descrevem a jornada de uma oportunidade. As **fases de entrega do produto** indicam quando cada capacidade será disponibilizada. Uma etapa não equivale a uma entrega. A etapa e o estado de cada atendimento devem aparecer em texto, com pendências e histórico; cores são apenas apoio visual.

| Etapa do atendimento | Marco de entrada | Resultado esperado | Entrega da capacidade |
| --- | --- | --- | --- |
| 1. Entrada e agendamento | Lead registrado | Responsável definido, horário confirmado e convite enviado | Inicial |
| 2. Reunião, transcrição e minuta | Reunião confirmada como realizada | Dados conferidos, pendências identificadas, primeira minuta e lista documental geradas | Inicial |
| 3. Documentos e parecer | Documentos solicitados ou recebidos | Documentação suficiente, parecer e contrato revisados e aprovados pelo jurídico | Recebimento e acompanhamento: inicial; análise, parecer e aprovação: evolução 1 |
| 4. Aceite, assinatura e início do serviço | Versões aprovadas para apresentação | Resposta do cliente, assinaturas concluídas e caso aberto | Contratação: evolução 2; execução: evolução 3 |

**Entrega inicial — núcleo operacional.** Inclui administração de parceiros, usuários, acessos e modelos de contrato; cadastro e distribuição de leads; fila comercial; disponibilidade do Outlook; agendamento, evento e link do Teams; convites, reagendamento e avisos; vínculo da transcrição; extração assistida com conferência humana; primeira minuta; lista de documentos; envio e acompanhamento dos arquivos pelo parceiro; e visão do estado e das pendências. A minuta termina no estado **gerada**, sem revisão ou aprovação jurídica. Documentos podem ser recebidos e acompanhados, sem análise de suficiência nesta entrega.

**Evolução 1 — análise jurídica.** Acrescenta verificação de suficiência, pedidos de complemento, cruzamento com dados da reunião, minuta de parecer, revisão, ajustes e aprovação jurídica das versões apresentáveis.

**Evolução 2 — contratação.** Acrescenta apresentação ao cliente, aceite ou recusa, negociação, envio da versão final à Clicksign, acompanhamento de assinaturas e abertura do caso após todas as assinaturas exigidas.

**Evolução 3 — execução.** Acrescenta tarefas do serviço jurídico, comunicação a financeiro e controladoria, gestão de pendências da execução e indicadores. A prestação jurídica continua sob responsabilidade da equipe da Goulart.

### User Story 1 — Administrar parceiros e acessos (Prioridade: P1; entrega inicial)

Como administrador, quero cadastrar parceiros e usuários, limitar suas permissões e gerir modelos de contrato, para que cada pessoa acesse apenas as informações e ações necessárias.

**Por que P1**: Os demais fluxos dependem de acesso controlado e de modelos aprovados.

**Teste independente**: Cadastrar parceiro e usuário, configurar menus e ações, bloquear o usuário e testar navegação normal e link direto.

**Cenários de aceite**:

1. **Dado** um parceiro ativo, **quando** o administrador cadastra um usuário e concede permissões dentro do escopo do parceiro, **então** esse usuário vê apenas os módulos autorizados e executa apenas as ações concedidas.
2. **Dado** um usuário do parceiro, **quando** tenta acessar por link direto um módulo, ação, atendimento ou documento não autorizado, **então** o acesso é negado e nenhum conteúdo sensível é exibido.
3. **Dado** um usuário bloqueado ou um parceiro com escopo reduzido, **quando** tenta continuar a operação, **então** o bloqueio ou a redução de escopo se aplica ao acesso aos dados e às ações.
4. **Dado** um modelo de contrato aprovado, **quando** o administrador cria nova versão, **então** a versão anterior permanece identificável nas minutas que a utilizaram.

### User Story 2 — Registrar e distribuir o lead (Prioridade: P1; entrega inicial)

Como cliente ou parceiro, quero informar o motivo e os contatos do atendimento; como comercial, quero receber a oportunidade na fila, para iniciar o acompanhamento sem perder dados ou documentos já enviados.

**Por que P1**: Cria a unidade de trabalho de todas as etapas.

**Teste independente**: Registrar um lead, atribuir um comercial e localizar a solicitação com seu estado e arquivos iniciais.

**Cenários de aceite**:

1. **Dados** nome, contato, e-mail e motivo válidos, **quando** cliente ou parceiro registra o lead, **então** uma solicitação identificável é criada e aparece na fila comercial.
2. **Dada** uma solicitação sem responsável, **quando** entra na fila, **então** permanece pendente de atribuição; após a definição, o comercial responsável é avisado.
3. **Dado** um arquivo enviado no início do atendimento, **quando** usuário autorizado consulta a solicitação, **então** o arquivo aparece vinculado a ela e pode ser classificado posteriormente.

### User Story 3 — Agendar e reagendar a reunião (Prioridade: P1; entrega inicial)

Como cliente, quero escolher um horário disponível e receber o convite; como comercial, quero acompanhar as escolhas e sugerir alternativas, para realizar a reunião sem conflito de agenda.

**Por que P1**: Viabiliza a passagem da entrada para a reunião.

**Teste independente**: Consultar agenda, escolher opção, confirmar e reagendar com atualização a todos os participantes.

**Cenários de aceite**:

1. **Dado** um comercial responsável, **quando** o cliente consulta opções, **então** vê horários da disponibilidade do Outlook desse comercial e pode escolher um ou pedir alternativas.
2. **Dado** um horário escolhido, **quando** ele deixa de estar disponível antes da confirmação, **então** a reunião não é confirmada e novas opções são oferecidas.
3. **Dada** a confirmação, **quando** o evento é criado no Teams, **então** o link consta no convite enviado a todos os participantes cadastrados e o atendimento mostra o horário confirmado.
4. **Dado** um reagendamento, **quando** o novo horário é confirmado, **então** evento e convites são atualizados, inclusive o link quando mudar, e o histórico registra a alteração.

### User Story 4 — Conferir a reunião e gerar a primeira minuta (Prioridade: P1; entrega inicial)

Como comercial, quero conferir dados propostos a partir da transcrição e obter uma minuta com pendências explícitas, para preparar o atendimento sem atribuir à inteligência artificial fatos ou decisões não confirmados.

**Por que P1**: É o resultado central da primeira entrega.

**Teste independente**: Associar uma transcrição, conferir dados, deixar campo ambíguo pendente e gerar minuta a partir de modelo aprovado.

**Cenários de aceite**:

1. **Dada** uma reunião confirmada como realizada e sua transcrição, **quando** o conteúdo é associado ao atendimento, **então** apenas usuários autorizados o consultam e o comercial pode conferir e corrigir as informações propostas.
2. **Dado** um dado ausente, ambíguo ou não confirmado, **quando** a extração propõe o preenchimento, **então** o dado permanece pendente e não aparece como fato acordado.
3. **Dados** serviço, tipo de contrato e modelo aprovado compatível, **quando** a minuta é gerada, **então** ela identifica a versão do modelo, exibe termos pendentes e tem estado **gerada**, sem revisão ou aprovação jurídica.
4. **Dado** que não existe modelo aprovado compatível, **quando** se solicita a minuta, **então** a geração é impedida, a pendência é exibida e o atendimento permanece consultável.

### User Story 5 — Solicitar e acompanhar documentos (Prioridade: P1; entrega inicial)

Como parceiro, quero conhecer a lista de documentos e enviar arquivos; como comercial, quero ver o que chegou e o que falta, para preparar o atendimento para análise posterior.

**Por que P1**: Completa o núcleo operacional e preserva a entrada dos documentos.

**Teste independente**: Gerar lista, enviar arquivo para um item e verificar recebido e pendente, sem declarar suficiência documental.

**Cenários de aceite**:

1. **Dados** serviço e informações conferidas, **quando** a lista é gerada, **então** seus itens ficam vinculados ao atendimento e o parceiro responsável recebe aviso sem conteúdo sensível.
2. **Dado** um item solicitado, **quando** o parceiro autorizado envia arquivo, **então** o arquivo fica vinculado ao atendimento e ao item, com autoria e data.
3. **Dada** uma lista parcialmente atendida, **quando** comercial ou parceiro autorizado abre o atendimento, **então** vê itens com arquivo recebido e itens pendentes, sem indicação automática de suficiência jurídica.

### User Story 6 — Analisar documentos e aprovar versões (Prioridade: P2; evolução 1)

Como jurídico, quero verificar documentos, revisar parecer e contrato e aprovar versões específicas, para apresentar ao cliente somente conteúdo validado por uma pessoa responsável.

**Por que P2**: Depende dos registros e arquivos da primeira entrega.

**Teste independente**: Solicitar complemento e, depois de documentação suficiente, revisar e aprovar versões rastreáveis.

**Cenários de aceite**:

1. **Dada** documentação insuficiente, **quando** o jurídico pede complemento, **então** o parceiro é informado e o atendimento permanece na etapa documental.
2. **Dada** documentação suficiente, **quando** se propõe uma minuta de parecer, **então** dados já conferidos são reaproveitados e divergências documentais ficam visíveis ao jurídico.
3. **Dada** alteração relevante comprovada por documento, **quando** o contrato é ajustado, **então** uma nova versão registra a alteração e não herda automaticamente aprovação anterior.
4. **Dadas** versões revisadas, **quando** o jurídico aprova parecer e contrato, **então** cada aprovação identifica versão e responsável; somente versões aprovadas podem ser apresentadas.

### User Story 7 — Responder à proposta e assinar (Prioridade: P2; evolução 2)

Como cliente, quero responder às condições; como comercial e jurídico, queremos registrar negociação e assinatura da versão final, para abrir o caso apenas após a contratação completa.

**Por que P2**: Exige aprovação jurídica prévia.

**Teste independente**: Exercitar recusa, ajuste e aceite; acompanhar assinaturas e confirmar a abertura do caso apenas após todas as exigidas.

**Cenários de aceite**:

1. **Dadas** versões aprovadas, **quando** são apresentadas ao cliente, **então** sua resposta fica vinculada às versões mostradas.
2. **Dada** uma recusa, **quando** o motivo é registrado, **então** a oportunidade é encerrada sem envio para assinatura ou abertura de caso.
3. **Dado** pedido de ajuste, **quando** surge nova versão, **então** ela retorna à aprovação jurídica; se o escopo mudar, o atendimento retorna antes à análise documental e jurídica.
4. **Dado** aceite de versão final aprovada e completa, **quando** ela é enviada à Clicksign, **então** cada assinatura exigida é acompanhada; o caso só é aberto após a confirmação de todas.

### User Story 8 — Iniciar e acompanhar o serviço (Prioridade: P3; evolução 3)

Como equipe da Goulart, quero iniciar tarefas do serviço e comunicar financeiro e controladoria após a contratação, para acompanhar execução e pendências.

**Por que P3**: Depende do caso aberto na evolução 2.

**Teste independente**: Confirmar assinaturas, abrir caso, arquivar contrato, criar tarefas iniciais e registrar avisos.

**Cenários de aceite**:

1. **Dado** um contrato com todas as assinaturas exigidas confirmadas, **quando** o caso é aberto, **então** o contrato assinado fica arquivado, tarefas iniciais são criadas e financeiro e controladoria são informados.
2. **Dado** um caso aberto, **quando** a equipe atualiza etapa ou pendência, **então** o acompanhamento mostra o estado e permite apurar indicadores sem substituir a prestação jurídica humana.

### Edge Cases

- Lead sem campo obrigatório: impedir criação e indicar o que corrigir, sem gerar solicitação parcial.
- Comercial não atribuído ou sem horários livres: manter solicitação na fila e permitir atribuição ou alternativas, sem confirmar horário fictício.
- Horário ocupado entre consulta e confirmação: refazer disponibilidade. Falha ao criar ou atualizar evento: não mostrar reunião como confirmada ou reagendada até haver confirmação do evento e link.
- Participante adicionado após agendamento: incluí-lo no evento e comunicar a alteração. Convite antigo não deve ser o único registro visível após reagendamento.
- Data da reunião alcançada sem comprovação de realização: manter estado pendente de confirmação; a passagem do tempo não conclui a reunião.
- Transcrição ausente, incompleta ou não vinculável: exibir pendência, não inventar dados e não gerar minuta como se a reunião estivesse documentada. Correções do comercial preservam valor anterior e autoria.
- Modelo não aprovado ou incompatível: impedir minuta e explicar pendência. Termos indefinidos nunca aparecem como acordados.
- Arquivo enviado antes da lista ou sem item: preservá-lo no atendimento para classificação autorizada, sem considerar item atendido automaticamente.
- Falha de push ou mensagem privada: manter tarefa ou pendência na interface e registrar falha de entrega.
- Parceiro desvinculado, usuário bloqueado ou acesso por link direto: negar visualização e ações sobre conteúdo sem permissão.
- Nas evoluções: documento contraditório, mudança de escopo, versão substituída, recusa ou assinatura faltante preservam os bloqueios e retornos das respectivas jornadas.

## Requirements *(mandatory)*

### Functional Requirements

**Acesso, administração e rastreabilidade — entrega inicial**

- **FR-001**: O administrador deve cadastrar parceiros e usuários individuais, atualizar seus dados e ativar ou bloquear seus acessos.
- **FR-002**: O administrador deve definir, por parceiro, módulos, funcionalidades e itens de menu disponíveis; permissões de usuário do parceiro não podem exceder esse escopo.
- **FR-003**: O Justina deve aplicar permissões à visualização e à execução de ações, inclusive por link direto e independentemente da visibilidade do menu.
- **FR-004**: Cada parceiro deve consultar apenas atendimentos e documentos aos quais esteja vinculado; acesso interno deve respeitar responsabilidades e permissões.
- **FR-005**: O administrador deve definir perfis autorizados para cada ação de inteligência artificial; ações não autorizadas devem ser recusadas.
- **FR-006**: Transcrições, documentos, pareceres e contratos devem ser exibidos apenas a perfis autorizados em todas as experiências do produto.
- **FR-007**: Alterações relevantes de dados da reunião, documentos, minutas, pareceres, estados, aprovações e recusas devem registrar autoria, data, estado e versão aplicável, preservando versões anteriores.
- **FR-008**: O administrador deve cadastrar, aprovar, atualizar e desativar modelos de contrato, identificando versões, serviço e tipo de contrato aplicáveis.

**Entrada e agendamento — etapa 1, entrega inicial**

- **FR-009**: Cliente ou parceiro deve poder registrar lead com nome, contato, e-mail e motivo; o Justina deve validar esses dados antes de criar solicitação.
- **FR-010**: Cada lead válido deve originar solicitação identificável na fila comercial, com estado, pendências, origem e documentos já recebidos.
- **FR-011**: O Justina deve definir comercial responsável conforme regra operacional vigente ou marcar a solicitação para atribuição; depois de definido, deve avisá-lo.
- **FR-012**: O Justina deve oferecer ao cliente opções da disponibilidade do Outlook do comercial responsável; o comercial deve poder sugerir alternativas.
- **FR-013**: O cliente deve poder escolher opção ou pedir outras datas; antes de confirmar, o Justina deve verificar novamente a disponibilidade e, em conflito, oferecer novas opções.
- **FR-014**: Após confirmação válida, o Justina deve criar evento da reunião no Teams, obter link e enviar convite com horário e link a todos os participantes cadastrados.
- **FR-015**: Ao reagendar, o Justina deve atualizar evento e avisar participantes sobre novo horário e link quando mudar, preservando histórico.
- **FR-016**: Ausência de resposta deve permanecer visível e pode originar lembretes conforme parâmetros operacionais; a data marcada, sozinha, não deve concluir a reunião.

**Reunião, minuta e documentos — etapas 2 e início da 3, entrega inicial**

- **FR-017**: O comercial deve poder registrar se a reunião ocorreu e manter pendência quando não houver confirmação.
- **FR-018**: O Justina deve associar a transcrição do Teams ao atendimento correspondente e permitir consulta apenas a usuários autorizados.
- **FR-019**: Com base na transcrição, o Justina deve propor campos estruturados para partes envolvidas, histórico, objetivo, escopo e condições discutidas, distinguindo proposta de dado conferido.
- **FR-020**: O comercial deve poder confirmar ou corrigir os campos; informação ausente, ambígua ou não confirmada deve permanecer pendente.
- **FR-021**: O Justina não deve apresentar conteúdo proposto por inteligência artificial como fato confirmado, condição acordada, cláusula aprovada ou decisão jurídica sem confirmação humana correspondente.
- **FR-022**: O Justina deve selecionar apenas modelo aprovado compatível com serviço e tipo de contrato e gerar a primeira minuta com identificação da versão do modelo; sem modelo compatível, deve impedir geração e indicar pendência.
- **FR-023**: A primeira minuta deve identificar termos indefinidos e ter estado **gerada**; esse estado não significa **revisada**, **aprovada** ou **assinada**, nem autoriza apresentação final ou assinatura.
- **FR-024**: Com base no serviço e nas informações coletadas, o Justina deve gerar lista de documentos necessários, vinculá-la ao atendimento e avisar o parceiro responsável.
- **FR-025**: O parceiro autorizado deve poder enviar arquivo para item da lista; cada arquivo deve manter vínculo com atendimento, item, remetente e data. Arquivos anteriores à lista devem permanecer vinculados até classificação autorizada.
- **FR-026**: Comercial e parceiro autorizado devem ver itens com arquivo recebido e itens pendentes; na primeira entrega, esse estado não equivale a suficiência documental.
- **FR-027**: A área comercial deve exibir em texto etapa, estado e pendências; mudanças devem decorrer de respostas ou eventos confirmados e conservar histórico.

**Notificações e falhas — entrega inicial**

- **FR-028**: Usuários internos devem poder receber, conforme evento e preferência, push no navegador/PWA e mensagem privada no Teams; parceiros devem poder receber push no navegador/PWA para suas ações.
- **FR-029**: Convites e alterações de reunião devem ser comunicados pelo evento de calendário; avisos operacionais devem indicar ação e levar usuário autorizado ao atendimento, sem conteúdo sensível no aviso.
- **FR-030**: Falha de entrega de aviso não deve remover tarefa ou pendência do Justina; a falha deve ficar identificável para acompanhamento.

**Análise jurídica — evolução 1**

- **FR-031**: O jurídico deve poder avaliar suficiência documental, pedir complemento ao parceiro e manter atendimento na etapa 3 enquanto houver insuficiência.
- **FR-032**: Com documentação suficiente, o Justina deve reaproveitar dados já conferidos, apontar divergências documentais e poder preparar minuta de parecer para revisão humana.
- **FR-033**: Documentos devem alterar minuta contratual somente se completarem ou modificarem informação relevante; cada alteração deve gerar versão rastreável sem herdar aprovação anterior.
- **FR-034**: O jurídico deve poder revisar, pedir ajustes e aprovar versões específicas de parecer e contrato; apenas versões aprovadas podem ser liberadas para apresentação ao cliente.

**Contratação — evolução 2**

- **FR-035**: Após aprovação jurídica, o Justina deve apresentar ao cliente parecer e condições e registrar resposta vinculada às versões apresentadas.
- **FR-036**: Em recusa, a oportunidade deve ser encerrada com motivo; em pedido de ajuste, novas versões retornam à aprovação; mudança de escopo retorna antes à análise documental e jurídica.
- **FR-037**: Após aceite, somente versão final aprovada e com dados completos deve poder ser enviada à Clicksign para assinatura dos signatários exigidos.
- **FR-038**: O Justina deve acompanhar cada assinatura exigida e poder lembrar signatários pendentes; sem confirmação de todas, não deve abrir caso.
- **FR-039**: Confirmadas todas as assinaturas exigidas, o Justina deve abrir caso e arquivar contrato assinado, preservando vínculo com o atendimento.

**Execução — evolução 3**

- **FR-040**: Depois da abertura do caso, o Justina deve criar tarefas iniciais, informar financeiro e controladoria e acompanhar etapas e pendências do serviço executado pela Goulart.
- **FR-041**: O acompanhamento da execução deve permitir apurar indicadores operacionais a partir dos estados e eventos registrados.

### Key Entities *(include if feature involves data)*

- **Parceiro e usuário**: identificação, estado de acesso, vínculo e credenciais individuais.
- **Perfil e permissão**: escopo por módulo, função, ação e conteúdo, inclusive inteligência artificial; permissão individual do parceiro limitada pelo escopo dele.
- **Lead e atendimento**: dados iniciais, origem, parceiro, comercial responsável, etapa, estado, pendências e histórico; agrega reunião, transcrição, documentos e versões.
- **Participante e reunião**: convidados, horário, histórico de reagendamentos, ocorrência confirmada, evento e link do Teams.
- **Transcrição e dado de reunião**: conteúdo associado; campo proposto, confirmado, corrigido ou pendente, com autoria e histórico.
- **Modelo e minuta contratual**: serviço e tipo aplicáveis, aprovação e versão do modelo; versões, estado e pendências da minuta.
- **Item documental e documento**: item da lista, arquivo recebido, vínculos, origem e data.
- **Parecer técnico**: versões propostas, revisadas e aprovadas pelo jurídico, a partir da evolução 1.
- **Resposta, assinatura e caso**: resposta vinculada às versões apresentadas; signatários e confirmações; caso e contrato assinado, a partir da evolução 2.
- **Notificação e evento de histórico**: destinatário, ação, entrega ou falha, autoria e momento da mudança, sem conteúdo sensível no aviso.

## Success Criteria *(mandatory)*

### Measurable Outcomes

Os critérios **SC-001 a SC-006** avaliam a entrega inicial em homologação com usuários representativos. **SC-007 e SC-008** aplicam-se apenas às evoluções indicadas.

- **SC-001**: Pelo menos 90% dos participantes de teste conseguem registrar lead válido e localizar o atendimento na fila, sem ajuda, em até 3 minutos.
- **SC-002**: Em 100% dos testes de agendamento e reagendamento, o horário confirmado corresponde a evento existente e todos os participantes cadastrados recebem convite ou atualização com link válido.
- **SC-003**: Em 100% dos testes de conflito, horário ocupado não é confirmado e o cliente recebe novas opções.
- **SC-004**: Em 100% das minutas geradas na homologação, a versão do modelo é identificável, termos sem confirmação aparecem como pendentes e o estado não indica aprovação jurídica.
- **SC-005**: Em 100% dos testes de acesso entre parceiros, por navegação ou link direto, atendimentos, documentos e transcrições de outro parceiro não são exibidos nem modificáveis.
- **SC-006**: Pelo menos 90% dos usuários comerciais e parceiros do piloto identificam a etapa do atendimento e os documentos pendentes sem orientação externa.
- **SC-007** *(evolução 1)*: Em 100% dos testes de apresentação, parecer e contrato só ficam disponíveis ao cliente depois da aprovação jurídica das versões apresentadas.
- **SC-008** *(evolução 2)*: Em 100% dos testes de abertura de caso, ele permanece fechado até confirmação de todas as assinaturas exigidas; recusa ou ajuste não o abre.

## Assumptions

- A definição de comercial responsável segue regra operacional a configurar ou atribuição humana; esta spec não determina critérios de distribuição.
- O negócio definirá participantes dos convites, signatários exigidos e dados que compõem contrato completo; a primeira entrega não presume pessoas ou campos além dos informados.
- O negócio aprovará e manterá modelos contratuais, critérios de compatibilidade e conteúdo da lista documental. O Justina não inventa cláusulas nem documentos obrigatórios.
- O negócio definirá eventos que geram lembretes, frequência e preferências de canal. Falha de aviso não altera o estado do atendimento.
- Disponibilidade, eventos e transcrições dependem de acesso autorizado aos serviços Microsoft 365; assinatura depende de acesso à Clicksign na evolução 2. Indisponibilidades deixam pendência visível, sem simular conclusão.
- Regras legais específicas, prazos de retenção e critérios de suficiência documental não foram informados e exigem definição do negócio antes de incorporá-los ao fluxo correspondente.
- Conteúdo produzido por inteligência artificial é sempre proposta sujeita a conferência; aprovação jurídica e confirmação das assinaturas são atos distintos e explícitos.
