# Limites de contratos das evoluções

Este documento reserva fronteiras, sem declarar rotas ou serviços implementados na entrega inicial. Detalhar contratos HTTP e migrações em cada evolução, após validação de regras de negócio faltantes.

| Fase | Entradas futuras | Pré-condição e efeito externo | Critérios |
| --- | --- | --- | --- |
| Evolução 1 | Conferência de recebimento/suficiência, pedido de complemento, liberação para extração, conferência de dados e aprovação de versão do parecer | Somente jurídico autorizado libera documento para análise; extração exige também permissão própria da ação de IA, revalidada antes da integração. PDF texto/imagem exige origem verificável. Parecer só apresentável após aprovação da versão | US6, FR-005, FR-031–FR-034, SC-007/SC-009 |
| Evolução 2 | Parecer aprovado disponibilizado a usuário autorizado, registro da resposta obtida com cliente fora da Justina, versão final do contrato, aprovação, Clicksign e eventos de assinatura | Sessão de equipe interna/parceiro e vínculo ao atendimento; registrar autor, momento e versão apresentada; mudança invalida aprovação pertinente; assinatura é externa e caso exige todas confirmações | US7, FR-035–FR-040, SC-008 |
| Evolução 3 | Abertura/atualização de tarefas de execução, avisos financeiro/controladoria, indicadores | Somente caso aberto; estados e eventos alimentam indicadores, sem automatizar prestação jurídica | US8, FR-041–FR-042 |

As duas PWAs podem ganhar telas dessas fases quando cada evolução chegar. Não criar cache offline de conteúdo jurídico como consequência automática dessa expansão; a política FR-047 continua restritiva até nova decisão funcional e de segurança. Clicksign não faz parte do compose nem das credenciais exigidas para homologar a entrega inicial.

Cliente final não ganha login, cadastro público, portal ou concessão temporária em nenhuma evolução deste desenho. `ClientResponse` é registro de resposta externa feito por usuário autorizado, com autoria e versão, e não identidade ou sessão do cliente. Parecer não aprovado continua bloqueado; convites Teams e assinatura Clicksign permanecem externos à autenticação da Justina.
