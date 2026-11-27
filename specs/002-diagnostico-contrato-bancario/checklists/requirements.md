# Checklist de qualidade — Diagnóstico de contrato bancário

**Criado em** 2026-11-26

**Especificação** [Cadastro de lead e diagnóstico](../spec.md)

## Qualidade do conteúdo

- [x] A especificação descreve o comportamento observável e o valor para parceiro e equipe interna.
- [x] As seções obrigatórias foram preenchidas em linguagem acessível.
- [x] As decisões técnicas de implementação ficam para o plano.

## Cobertura dos requisitos

- [x] Os cenários cobrem cadastro com contrato obrigatório e anexos complementares opcionais.
- [x] Os cenários distinguem PDFs textuais, digitalizados e mistos, e cobrem erros e dados pendentes.
- [x] Todos os cabeçalhos das duas abas do espelho têm correspondência na especificação, com a respectiva origem ou decisão esperada na revisão.
- [x] A especificação cobre o registro dos campos no banco, a consulta do resultado e o uso dos dados corrigidos no diagnóstico sem depender do Excel.
- [x] Os requisitos cobrem revisão com e sem edição, autoria, aprovação explícita e emissão do PDF com a logo da Justina.
- [x] Os requisitos cobrem acompanhamento em ambas as áreas, acesso por vínculo e retirada do agendamento no CRM.
- [x] Os critérios de sucesso são verificáveis sem conhecer a implementação.
- [x] As premissas, dependências e limites estão registrados.
- [ ] A extração e o modelo editorial foram homologados com contratos representativos.
- [ ] Foi definido o tratamento dos agendamentos já abertos e dos atendimentos que dependem das etapas posteriores de reunião.

As duas pendências são decisões de produto para aceite e transição. Este checklist avalia a especificação.
