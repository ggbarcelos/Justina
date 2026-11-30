# Testar OpenRouter

Aplique as migrações pelo procedimento do ambiente. Configure os segredos da API como `OpenRouter__ApiKey` e `OpenRouter__ManagementKey`. Entre como o administrador inicial e abra **Visão geral → Gestão do OpenRouter**. Confira o saldo, salve um limite, cadastre um prompt de demonstração com um modelo de texto compatível com retenção zero e habilite a atividade. Execute o exemplo fictício e confira a linha e o total de custo. Compras e recargas ficam na tela de créditos do provedor.

Para conferir as configurações independentes, cadastre duas ações com códigos diferentes, como `extracao-dados-bancarios` e `diagnostico-contrato`, cada uma com prompt e modelo próprios. Selecione alternadamente as ações na lista e confirme que cada configuração preserva seus valores. O teste fictício é a única execução integrada nesta entrega; o cadastro das ações não executa a extração ou o diagnóstico reais.

Na escolha do modelo, confira que a lista contém apenas famílias Claude e GPT com a maior versão de cada família disponível no catálogo e seus preços de entrada e saída. Uma configuração previamente salva com versão antiga deve ser sinalizada para troca sem apagar o prompt.

O alerta é exibido ao consultar o painel. O relatório cobre o uso registrado pelo Justina nos últimos 30 dias. Custos podem ficar indisponíveis em falhas do provedor. A demonstração pode consumir créditos.
