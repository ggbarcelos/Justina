# Testar OpenRouter

Aplique as migrações pelo procedimento do ambiente. Configure os segredos da API como `OpenRouter__ApiKey` e `OpenRouter__ManagementKey`. Entre como o administrador inicial e abra **Visão geral → Gestão do OpenRouter**. Confira o saldo, salve um limite, cadastre um prompt de demonstração com um modelo de texto compatível com retenção zero e habilite a atividade. Execute o exemplo fictício e confira a linha e o total de custo. Compras e recargas ficam na tela de créditos do provedor.

Para conferir as configurações independentes, cadastre duas ações com códigos diferentes, como `extracao-dados-bancarios` e `diagnostico-contrato`, cada uma com prompt e modelo próprios. Selecione alternadamente as ações na lista e confirme que cada configuração preserva seus valores. A ação `extracao-dados-bancarios` é usada no processamento de contratos de parceiros autorizados; o diagnóstico não está integrado à IA.

Para testar a extração, configure a ação exata `extracao-dados-bancarios`, sua instrução e um modelo compatível com retenção zero; configure a chave também no worker. Em **Parceiros e acessos**, conceda **Extrair conteúdo de documentos** no escopo do parceiro e nas permissões do contato (`ai/document/extract`). Entre no Partner com esse contato e envie um PDF fictício de contrato bancário. No CRM interno, acompanhe a extração, confira cada campo e sua evidência no PDF e confira o custo em OpenRouter. Use somente dados fictícios no teste. Falhas de permissão, configuração ou resposta aparecem na tela de revisão. A demonstração do painel não precisa estar habilitada para a extração.

Na escolha do modelo, confira que a lista contém apenas famílias Claude e GPT com a maior versão de cada família disponível no catálogo e seus preços de entrada e saída. Uma configuração previamente salva com versão antiga deve ser sinalizada para troca sem apagar o prompt.

O alerta é exibido ao consultar o painel. O relatório cobre o uso registrado pelo Justina nos últimos 30 dias. Custos podem ficar indisponíveis em falhas do provedor. A demonstração pode consumir créditos.
