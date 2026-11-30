# Arquitetura — OpenRouter

[Constituição](../../.specify/memory/constitution.md) · [Operação](quickstart.md)

A convenção de referência fica em `~/.codex/memories/vertical-slice-conventions.md`.
O painel chama a API interna. A API verifica a sessão e compara seu usuário com o administrador inicial registrado no bootstrap. Mutações exigem CSRF. Credenciais são lidas da configuração do servidor. O Postgres guarda as configurações e os eventos de uso. A chamada registra uma execução pendente antes do envio e grava o custo declarado pelo provedor quando disponível. Não há repetição automática de chamadas pagas. O histórico retém metadados e exclui a resposta do modelo.

O saldo e as inferências usam credenciais distintas. A demonstração envia o prompt configurado e uma entrada fictícia. A extensão a um fluxo jurídico exige autorização específica por ação, classificação da informação enviada e revisão humana, conforme FR-005 e FR-021.

Cada ação de IA tem um código estável e uma linha própria em `ai_prompts`, contendo seu modelo, prompt e estado da demonstração. A chave primária pelo código permite configurar, por exemplo, extração de dados bancários e diagnóstico com instruções e modelos diferentes; o relatório de consumo usa o mesmo código para separar os custos. O painel seleciona uma ação por vez, preserva o código ao editar e impede que o cadastro de uma nova ação sobrescreva uma existente na interface. No estágio atual, apenas a demonstração consome essas configurações. Os processos reais devem consultar a configuração da respectiva ação quando forem integrados, respeitando os gates de autorização e revisão da feature.
