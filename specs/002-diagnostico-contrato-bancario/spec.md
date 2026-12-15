# Especificação funcional — Cadastro de lead e diagnóstico de contrato bancário

**Criada em** 2026-11-26

**Estado** Rascunho de mudança de fluxo

**Origem** Decisão de produto de 2026-11-26 sobre o CRM da Justina e planilha de referência `Espelho de contratos - modelo.xlsx`, abas `Banco 01` e `Banco 02`.

## Cenários e testes

O parceiro cadastra o lead com o contrato bancário obrigatório e pode anexar extratos e outros documentos complementares. A Justina lê o contrato, monta automaticamente um diagnóstico preliminar para conferência interna e acompanha o atendimento no Kanban até a publicação do PDF aprovado. O novo fluxo substitui pedido, encaminhamento e confirmação de reunião, escolha de horários, links Teams e convites pelo CRM.

### US1 — Cadastrar um lead com o contrato bancário · P1

Como parceiro comercial, quero anexar o contrato bancário no cadastro do lead, para iniciar a análise e acompanhar a solicitação pelo Kanban.

**Teste independente** — Cadastrar um lead com um PDF de contrato, repetir com um contrato digitalizado e tentar cadastrar outro lead somente com um extrato.

1. Com os dados obrigatórios do lead preenchidos e um PDF de contrato, a confirmação cria um lead vinculado ao parceiro e coloca o cartão no estado **Em extração**.
2. Se houver apenas extratos ou outros anexos, o formulário indica que falta o contrato e mantém os dados preenchidos para correção. Nenhum lead é confirmado.
3. Se o contrato for inválido ou o envio falhar, o erro aparece no próprio campo com uma ação para corrigir ou tentar novamente. Uma repetição do envio após resposta incerta não duplica o lead.
4. Extratos e outros documentos complementares são opcionais e aparecem no atendimento com sua categoria. O contrato usado na extração fica identificado separadamente.

### US2 — Obter o diagnóstico preliminar · P1

Como integrante autorizado da equipe interna, quero receber um diagnóstico preenchido a partir do contrato, para concentrar a revisão nas informações que precisam de conferência.

**Teste independente** — Usar dois PDFs com conteúdo equivalente, um com texto selecionável e outro composto por imagens, e comparar os dados reconhecidos e as páginas de origem.

1. Após o cadastro, a Justina extrai o texto disponível e reconhece texto nas páginas digitalizadas, inclusive em PDFs que misturam os dois tipos de página. O diagnóstico preliminar é criado automaticamente e o cartão avança para **Em revisão**.
2. O diagnóstico organiza os dados localizados por categoria e permite ao revisor conferir a página de origem de cada dado extraído. Um dado ausente, ilegível ou ambíguo fica identificado como pendente.
3. Se o contrato inteiro estiver ilegível ou a extração falhar, o cartão sinaliza **Com pendência** e indica a ação cabível. Corrigir o arquivo ou repetir o processamento mantém o histórico e um único rascunho em revisão para a versão vigente.
4. Se o contrato informar juros acrescidos de um indexador, a revisão apresenta a fórmula e sua periodicidade junto à taxa contratada e o indexador na coluna correspondente. Não apresenta a sobretaxa isolada como taxa total nem converte juros mensais em anuais.
5. Se o contrato mostrar apenas o valor original ou um saldo em data anterior, o saldo devedor vigente fica pendente. Se a taxa de referência do BACEN não estiver documentada, ela também fica pendente.
6. Os campos de encaminhamento do espelho ficam disponíveis à equipe interna para decisão e registro. A extração não preenche automaticamente essas decisões.
7. Após a extração, a equipe reabre o atendimento e encontra os dados registrados no sistema, com as respectivas evidências ou pendências. O fluxo completo funciona sem importar, preencher ou consultar uma planilha.

### US3 — Revisar e aprovar o diagnóstico · P1

Como integrante autorizado da equipe interna, quero conferir e, se necessário, editar o diagnóstico antes de aprová-lo, para emitir um PDF que reflita o conteúdo validado.

**Teste independente** — Aprovar um rascunho sem alterações, editar e aprovar outro, e verificar que cada PDF corresponde à versão aprovada.

1. A equipe autorizada acessa o rascunho e o contrato vinculado, pode corrigir os dados ou o texto e pode aprovar sem editar quando o conteúdo estiver adequado.
2. A aprovação exige ação explícita. O histórico identifica a versão aprovada, o responsável e a data. Uma aprovação concorrente com edição deve usar a revisão atual ou solicitar nova conferência.
3. Depois da aprovação, a Justina gera um PDF com a logo oficial da Justina, título, identificação do atendimento, seções claras e paginação. A diagramação mantém contraste, alinhamento e leitura consistentes em tela e impressão, inclusive em documentos longos.
4. O PDF só fica disponível quando a geração termina com sucesso. Se falhar, a aprovação é preservada e a equipe pode retentar a emissão da mesma versão. Uma repetição da operação mantém um único PDF publicado para aquela versão.

### US4 — Acompanhar o atendimento pelo Kanban · P1

Como parceiro comercial, quero acompanhar o andamento do diagnóstico dos meus leads, para identificar o que está em processamento, o que depende de ação e o que foi concluído.

**Teste independente** — Acompanhar um lead da extração à emissão e verificar nas duas áreas que o cartão mostra o estado correto para cada usuário.

| Estado | O que o cartão informa |
| --- | --- |
| Em extração | Contrato recebido e processamento em andamento |
| Com pendência | Motivo apropriado ao perfil e ação disponível, quando houver |
| Em revisão | Diagnóstico disponível para conferência pela equipe interna |
| Aprovado | Diagnóstico aprovado pela equipe. O cartão indica se o PDF está sendo gerado, se houve falha ou se está disponível |

1. O estado do cartão acompanha o processamento, a revisão humana e a emissão do PDF. A transição para **Aprovado** exige a aprovação na revisão do diagnóstico.
2. O parceiro vê apenas leads do próprio vínculo para os quais tem acesso. O quadro interno mostra as ações autorizadas de revisão e resolução de pendências. Links diretos estão sujeitos às mesmas permissões.
3. Formulário, quadro e revisão usam a identidade visual da Justina, hierarquia clara, ações legíveis e mensagens de andamento junto à ação correspondente. O estado aparece em texto, com foco visível e controles operáveis por teclado e toque. Em telas estreitas, o quadro mantém os cartões legíveis e as ações acessíveis.
4. Após a transição, a área do parceiro e o CRM interno deixam de oferecer ações de reunião para os atendimentos deste fluxo. Registros históricos de reunião permanecem consultáveis conforme as permissões existentes.

### Casos de borda

- PDF protegido por senha, corrompido ou ilegível: indicar a pendência adequada e permitir a substituição autorizada. Conteúdo incerto não é tratado como confirmado.
- Substituição do contrato durante extração ou revisão: invalidar o processamento anterior para a versão em andamento, reiniciar a extração e impedir aprovação com base na versão substituída. O histórico continua vinculado às respectivas versões.
- Lead anterior sem contrato: conservar seus dados. A entrada no novo processamento exige o envio de um contrato.
- PDF aprovado ainda indisponível: mostrar o estado da emissão sem oferecer um download quebrado.

## Requisitos

### Requisitos funcionais

- **FR-001** — Exigir pelo menos um contrato bancário em PDF para confirmar um novo lead. Vincular o contrato, o parceiro e a autoria do cadastro ao atendimento. Quando houver mais de um contrato anexado, identificar qual será a fonte daquele diagnóstico.
- **FR-002** — Permitir anexos complementares opcionais, incluindo extratos, com categoria e vínculo ao atendimento. A extração desta entrega usa o contrato identificado como fonte do diagnóstico.
- **FR-003** — Iniciar a extração automaticamente após o recebimento do contrato e ler PDFs textuais, digitalizados e mistos. Mostrar o resultado ou a pendência de processamento no atendimento.
- **FR-004** — Gerar automaticamente um diagnóstico preliminar usando o mapeamento do espelho de contratos. Para contratos enviados por parceiros autorizados, complementar o OCR com o prompt e o modelo configurados para extração de dados bancários. Registrar a página e a evidência de cada dado extraído e indicar campos ausentes, ambíguos ou sem evidência. O resultado é uma proposta sujeita à revisão humana.
- **FR-004b** — Na extração por IA, orientar a interpretação dos campos por um prompt editável e apresentar os motivos reconhecidos de pendência: não encontrado, ilegível, ambíguo ou conflitante. Preservar a exigência de evidência e manter divergências materiais para conferência; propostas equivalentes não devem gerar conflito apenas por espaços ou pontuação de abreviações.
- **FR-004c** — Tentar recuperar credor, mutuário, número do contrato, principal e juros remuneratórios com periodicidade e indexador aplicável antes de concluir o processamento. A revisão identifica quais desses dados ainda dependem de evidência. Para uma taxa fixa comprovada, a indicação de regime supre a exigência de indexador. Um preenchimento manual só resolve um dado essencial quando houver indicação de fonte. A completude dos dados é informativa e a aprovação jurídica permanece uma ação explícita de revisão.
- **FR-004a** — Em cada processamento contratual, consultar diretamente a série SGS 20769 do Banco Central e apresentar sua taxa anual mais recente, competência e data da consulta em São Paulo como referência separada do contrato. Se não houver dados ou a consulta falhar, informar a situação sem impedir a extração. A referência não determina a adequação da taxa ao contrato.
- **FR-005** — Permitir que a equipe interna autorizada confira as fontes, edite opcionalmente o diagnóstico e aprove explicitamente a revisão atual, com registro da autoria e do momento.
  A conclusão requer evidência para os dados essenciais e move o cartão para **Revisão concluída** nos dois quadros. O parceiro pode consultar os valores confirmados do seu próprio lead. O administrador interno pode excluir leads com registro de autoria. A exclusão fica indisponível no portal.
  Em campos com propostas para conferência, permitir marcar uma ou mais, consultar o trecho e a página de cada proposta e carregar os textos selecionados no editor. Ao salvar, o texto revisado preenche o campo ou substitui seu valor vigente. A edição sugere as páginas consultadas como fonte.
  Permitir solicitar análise com IA das propostas marcadas. A sugestão deve organizar os dados sustentados pelas evidências do campo e abrir como texto editável, com as respectivas páginas. Quando a divergência persistir ou o serviço estiver indisponível, informar o usuário e oferecer o preenchimento manual. Aplicar o valor somente ao salvar a revisão.
- **FR-006** — Gerar e disponibilizar o PDF da revisão aprovada, com a marca Justina e o conteúdo correspondente, a usuários autorizados. Rastrear falhas de emissão e permitir nova tentativa para a mesma versão.
- **FR-007** — Exibir os estados e ações autorizadas nos Kanbans do parceiro e da equipe interna, com atualização conforme o fluxo e indicação textual das pendências.
- **FR-008** — Desativar a abertura e o avanço de agendamentos originados pelo CRM também nos acessos diretos. A transição deve preservar dados históricos e tratar operações de convite ainda pendentes.
- **FR-009** — Controlar acesso por perfil e vínculo a contratos, anexos, rascunhos, dados extraídos e PDFs. Preservar autoria, versões e histórico sem expor conteúdo bancário em registros técnicos ou mensagens de erro.
- **FR-010** — Usar uma tabela do banco de dados da Justina como registro operacional dos dados estruturados do contrato. Vincular os dados ao atendimento e à versão do PDF que os originou, preservar o valor extraído e sua evidência quando houver correção humana e usar a revisão vigente como base do diagnóstico. O arquivo Excel serve como referência de campos.
- **FR-011** — Na conferência interna, informar por campo se a evidência da extração aparece no texto do PDF, no OCR ou em uma proposta da IA aceita pela validação. Apresentar a cobertura percentual de cada fonte sobre os campos extraídos, a proporção de propostas da IA aceitas e quantos campos a IA acrescentou além da leitura local. Indicar que as fontes podem se sobrepor e que esses percentuais não medem acurácia. Não armazenar nem exibir a transcrição bruta do OCR.

### Mapeamento do espelho de contratos

Os cabeçalhos das duas abas definem os campos de referência. Cada conjunto de dados se refere ao contrato identificado como fonte do diagnóstico. As abas usam nomes genéricos de bancos. A instituição do atendimento deve ser identificada pelo próprio contrato quando constar nele.

| Campo do espelho | Banco 01 | Banco 02 | Preenchimento no diagnóstico |
| --- | --- | --- | --- |
| Mutuário | A | A | Extrair o nome ou razão social do mutuário conforme o contrato. |
| Nº do contrato | B | B | Preservar o identificador como consta no documento, incluindo zeros iniciais quando houver. |
| Título da operação | C | C | Extrair a denominação da operação registrada pelo banco. |
| Finalidade da operação | D | D | Extrair a finalidade expressa no documento. |
| Origem dos recursos | E | E | Extrair a origem quando indicada. |
| Data da emissão | F | F | Extrair a data de emissão, distinguindo-a de assinatura e vencimento. |
| Valor do contrato | G | G | Extrair o valor contratado e a moeda. Manter separado do saldo devedor. |
| Garantia | H | H | Extrair as garantias descritas. |
| Avalista (nome completo, CPF ou CNPJ) | I | I | Extrair nome e documento de cada avalista identificado, quando informados. |
| Saldo devedor vigente | J | J | Registrar o saldo somente com evidência da posição vigente e sua data-base. Um saldo histórico não preenche essa coluna. |
| Taxa de juros contratada / taxa de juros contratada a.a. | K | K | Mostrar a taxa e a periodicidade declarada na mesma coluna, preservando a fórmula quando houver indexador. A aba Banco 02 indica taxa anual; se o contrato trouxer taxa mensal, manter a periodicidade original sem conversão. |
| Indexador variável | — | L | Extrair quando explícito, como CDI ou Selic. Registrar separado da taxa contratada. |
| Taxa de juros BACEN | L | M | Usar apenas se houver referência explícita, com fonte, período e modalidade quando disponíveis. Quando ausente, indicar pendência de conferência, sem substituir pela taxa contratada. |
| Prazo de pagamento | M | N | Extrair o prazo ou número de parcelas informado. Uma data de vencimento isolada não equivale ao prazo. |
| Contrato objeto de renegociação / renegociação administrativa | N | O | Encaminhamento definido pela equipe interna. |
| Contrato objeto de alongamento MCR | O | P | Encaminhamento definido pela equipe interna. |
| Contrato objeto de defesa judicial | P | Q | Encaminhamento definido pela equipe interna. |
| Contrato objeto de ação revisional | Q | R | Encaminhamento definido pela equipe interna. |
| Observações | R | S | Campo editável na revisão para registrar ocorrências, dúvidas e contexto. |

Os valores de exemplo da aba `Banco 02` servem apenas para interpretar o modelo. Os totais e a média que aparecem nas abas não compõem a extração por contrato. O modelo tem uma soma na coluna de avalista (`Banco 01!I7` e `Banco 02!I6`), sem correspondência com o cabeçalho. Essa fórmula não define cálculo para o diagnóstico.

A instituição financeira permanece como identificação do banco, conforme decisão do usuário. A periodicidade é contexto da taxa, e a data-base é evidência do saldo, não colunas adicionais. Taxa anual separada, vencimento final e saldo histórico não são campos do novo espelho. Registros e revisões anteriores permanecem preservados; a consulta automática ao BACEN continua como referência separada do conteúdo contratual.

De/para para os identificadores usados pela aplicação:

| Planilha | Campo da Justina |
| --- | --- |
| Mutuário | `borrower` |
| Nº do contrato | `contract_number` |
| Título da operação | `operation_title` |
| Finalidade da operação | `purpose` |
| Origem dos recursos | `funding_source` |
| Data da emissão | `issue_date` |
| Valor do contrato | `contract_amount` |
| Garantia | `collateral` |
| Avalista | `guarantor` |
| Saldo devedor vigente | `current_balance` |
| Taxa de juros contratada / contratada a.a. | `contract_interest`, com `contract_interest_period` como contexto |
| Indexador variável | `variable_index` |
| Taxa de juros BACEN | `bacen_interest`, para taxa expressa no contrato; a referência SGS consultada é exibida separadamente |
| Prazo de pagamento | `payment_term` |
| Renegociação administrativa | `renegotiation`, revisão humana |
| Alongamento MCR | `mcr_extension`, revisão humana |
| Defesa judicial | `judicial_defense`, revisão humana |
| Ação revisional | `revision_action`, revisão humana |
| Observações | `notes`, revisão humana |

### Entidades principais

- **Lead** — Atendimento vinculado a um parceiro, com autoria, estado do CRM e documentos associados.
- **Contrato bancário** — PDF identificado como fonte, com versão e resultado de extração. Extratos e demais anexos são documentos complementares.
- **Registro de dados contratuais** — Campos do espelho armazenados no banco, com vínculo à versão do contrato, evidências, pendências e histórico de correções.
- **Diagnóstico** — Resultado da extração organizado para revisão, com campos, referências, pendências e versões editáveis até a aprovação.
- **PDF aprovado** — Arquivo que representa uma versão aprovada, vinculado ao atendimento e controlado pelas permissões de acesso.

## Critérios de sucesso

- **SC-001** — Todos os casos de homologação sem contrato, inclusive com anexos opcionais, são bloqueados antes da confirmação do cadastro.
- **SC-002** — Um PDF textual, um digitalizado e um misto produzem os campos aplicáveis do espelho a partir dos dados verificáveis de cada amostra. A homologação cobre taxas com periodicidades distintas, taxa com indexador, campo ausente ou ilegível, saldo histórico, ausência de referência BACEN e encaminhamentos reservados à revisão humana.
- **SC-003** — A aprovação com edição e a aprovação direta emitem uma cópia da versão aprovada em PDF. As duas amostras exibem a logo, ficam legíveis em tela e impressão e apresentam seções completas sem cortes ou sobreposições.
- **SC-004** — O mesmo atendimento percorre os estados do Kanban com mensagens coerentes em ambas as áreas. Os testes de acesso cruzado entre parceiros recusam a leitura do cartão e dos arquivos.
- **SC-005** — O percurso de cadastro até PDF aprovado pode ser concluído nas telas internas e do parceiro sem qualquer etapa de reunião, inclusive quando se tenta acessar diretamente as ações antigas do CRM.
- **SC-006** — Uma extração pode ser revisada, corrigida, reaberta e usada para gerar o diagnóstico sem acesso ao Excel. Na reabertura, os dados, suas referências e as correções ficam disponíveis à equipe autorizada.

## Premissas e limites

- O diagnóstico é factual e usa o espelho como referência de campos. Amostras representativas serão usadas para homologar a extração e o modelo editorial. A consulta automática ao BACEN limita-se à série 20769; cruzamento com extratos e conclusões jurídicas automáticas ficam fora desta entrega.
- O parceiro acompanha o status. O acesso ao PDF publicado depende das permissões definidas para o atendimento. Rascunho, edição e aprovação pertencem à equipe interna autorizada.
- O novo fluxo termina no PDF aprovado. Esta mudança não define sucessores para ata, pré-contrato, parecer jurídico ou contratação que dependiam da reunião. A transição desses casos e dos pedidos já abertos deve ser decidida antes da retirada do fluxo em produção.
- A mudança substitui, na [feature de gestão do atendimento](../001-gestao-atendimento-juridico/spec.md), as decisões de entrada, agenda e convites para o CRM. Os artefatos de implementação anteriores permanecem como registro histórico até a reconciliação do plano.

## Parecer comercial por contrato

Para cada instrumento, a equipe pode consultar e corrigir com fonte os juros de mora, a multa por atraso, o vencimento antecipado, o tipo de garantia, a descrição e o valor dos bens, o enquadramento no crédito rural, as condições de prorrogação ou renegociação e as renegociações anteriores documentadas. Esses dados são internos e opcionais, sem efeito nas colunas do Excel.

Ao concluir a revisão, a equipe recebe um rascunho editável sobre alongamento, redução dos juros remuneratórios ou moratórios, risco alto e médio de perda de bens e defesa judicial do patrimônio em cenário de incapacidade de pagamento e cobrança. A ausência de evidência permite manter uma questão pendente. A equipe pode salvar o rascunho, preencher manualmente se a IA falhar e aprovar quando não houver pendências no parecer. O parceiro pode alternar os instrumentos revisados e consultar apenas as respostas aprovadas de cada parecer, sem justificativas internas.
