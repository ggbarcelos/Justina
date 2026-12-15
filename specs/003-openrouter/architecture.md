# Arquitetura — OpenRouter

[Constituição](../../.specify/memory/constitution.md) · [Operação](quickstart.md)

A convenção de referência fica em `~/.codex/memories/vertical-slice-conventions.md`.
O painel chama a API interna. A API verifica a sessão interna e o papel administrativo persistido, permitindo acesso a administradores e superadmins. Mutações exigem CSRF. Credenciais são lidas da configuração do servidor. O Postgres guarda as configurações e os eventos de uso. A chamada registra uma execução pendente antes do envio e grava o custo declarado pelo provedor quando disponível. Não há repetição automática de chamadas pagas. O histórico retém metadados e exclui a resposta do modelo.

O saldo e as inferências usam credenciais distintas. A demonstração envia o prompt configurado e uma entrada fictícia. A extensão a um fluxo jurídico exige autorização específica por ação, classificação da informação enviada e revisão humana, conforme FR-005 e FR-021.

Cada ação de IA tem um código estável e uma linha própria em `ai_prompts`, contendo seu modelo, prompt e estado da demonstração. A chave primária pelo código permite configurar, por exemplo, extração de dados bancários e diagnóstico com instruções e modelos diferentes; o relatório de consumo usa o mesmo código para separar os custos. O painel seleciona uma ação por vez, preserva o código ao editar e impede que o cadastro de uma nova ação sobrescreva uma existente na interface. A extração de contratos enviados por parceiros usa a ação `extracao-dados-bancarios`, conforme [a arquitetura da extração](../002-diagnostico-contrato-bancario/architecture.md). O interruptor da demonstração controla apenas o teste fictício.

Cada prompt aceita até 100.000 caracteres. A API informa o limite ao painel e valida o salvamento; o Postgres conserva o texto integral sem migração. A aceitação da configuração não garante que o prompt e o documento caibam na janela de contexto do modelo escolhido, nem altera as restrições existentes de envio e resposta.

O painel disponibiliza um prompt recomendado editável para a extração bancária. A migração substitui somente a versão curta previamente identificada, preservando configurações diferentes. Contrato de saída e validação de evidência continuam impostos pelo processamento; a edição do prompt não altera as permissões nem aciona testes pagos.

O catálogo de escolha é consultado no OpenRouter em tempo de execução. A API expõe apenas modelos com endpoint de chat e IDs de texto das famílias Claude (Anthropic) e GPT (OpenAI). Dentro de cada família, compara a versão numérica do ID e retorna só a maior versão concreta; aliases `latest`, snapshots, variantes e versões antigas não entram na lista. Os preços exibidos são os valores atuais devolvidos pelo catálogo, por milhão de tokens. Configurações já salvas com modelos retirados da lista continuam visíveis para que o administrador possa migrá-las.

## Configuração do parecer no OpenRouter

A ação `parecer-comercial` tem modelo, prompt e consumo próprios. A migração cria a configuração com `openai/gpt-6-luna` e demonstração desabilitada, preservando configurações existentes. A equipe pode alterar o modelo e as orientações na administração. A API acrescenta regras obrigatórias de formato e evidência. A demonstração usa o mesmo processamento com dados fictícios. Sem configuração válida, a equipe pode preencher o parecer manualmente. A geração nunca recorre ao modelo ou ao prompt de `extracao-dados-bancarios`.

## Nome e configuração das ações

O nome exibido é editável. O código permanente identifica a integração e agrega o histórico de consumo mesmo depois de uma mudança de nome. Os totais e as execuções recentes usam o nome vigente e permitem abrir o editor. O painel reúne as configurações persistidas e os códigos presentes no consumo dos últimos 30 dias. Códigos sem configuração aparecem como pendentes com o último modelo conhecido quando disponível. Salvar a configuração preserva o código original.

A migração cadastra `revisao-propostas-contrato` com o modelo então usado pela extração ou, na ausência dele, GPT-6 Luna. Preserva configurações anteriores. A partir daí cada ação consulta seu próprio modelo e prompt. O exemplo da revisão usa garantias fictícias e o mesmo formato de resposta validado na conferência.

O prompt recomendado de parecer comercial orienta cinco respostas individuais. A migração atualiza somente o prompt padrão anterior e preserva personalizações administrativas. O servidor mantém as regras de formato das respostas e de revisão humana.
