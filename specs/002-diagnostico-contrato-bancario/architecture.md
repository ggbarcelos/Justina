# Arquitetura — Extração de dados contratuais

[Especificação](spec.md) · [Constituição](../../.specify/memory/constitution.md)

Convenção de referência em `~/.codex/memories/vertical-slice-conventions.md`.

| Fatia | Entrada | Dados e resultado |
| --- | --- | --- |
| Registrar lead parceiro | `POST /api/v1/leads` multipart | O contrato obrigatório, os extratos e os demais PDFs são recebidos na mesma operação. A API confere as permissões de cadastro e envio do parceiro da sessão. |
| Registrar contrato para extração | Cadastro parceiro ou PDF vinculado a atendimento existente | O identificador do documento e a operação pendente são persistidos juntos. A categoria do PDF identifica a fonte da extração. |
| Acompanhar análise | Consultas existentes de fila e detalhe | O estado do contrato mais recente vai aos Kanbans autorizados. Leads anteriores sem contrato aparecem em **Aguardando contrato**. |
| Processar contrato | Worker existente com serviço hospedado dedicado | A tabela `justina.contract_extractions` possui uma linha por documento. A concessão da execução expira e outra instância pode retomar. Somente a tentativa atual pode publicar. |
| Consultar dados contratuais | Consulta interna por atendimento e documento | Estado da extração, dados em campos estáveis, página e evidência. Campo ausente ou ambíguo fica em branco; decisões de revisão continuam reservadas à equipe. |

O worker copia o arquivo privado para um diretório temporário exclusivo, verifica o hash e lê cada página com Poppler. Quando a camada textual estiver ausente ou claramente degradada, renderiza a página e executa Tesseract. As ferramentas recebem caminhos internos e têm limites de execução. O PDF original fica intocado. Trechos do contrato e erros brutos dos processos ficam fora dos logs. O processamento passa pelo EF Core e usa chamadas diretas, sem nova biblioteca .NET.

Em `ready_for_review`, o resultado persiste os campos e suas evidências como JSON estruturado na tabela, junto ao estado e aos metadados de execução. O lote de campos faz parte de uma versão documental imutável. A aprovação e as correções versionadas do diagnóstico serão introduzidas na fatia correspondente. As duas pendências de homologação e transição da especificação continuam abertas e precedem a substituição do CRM em produção.


O cadastro grava o lead, o atendimento, os metadados e a operação de extração em uma transação. As reservas de limpeza do Storage são confirmadas em uma conexão separada antes do envio e travadas na transação que publica os documentos. Um envio parcial deixa apenas reservas de limpeza. Repetições com a mesma chave, autoria e conteúdo retornam o cadastro existente. O parceiro pode anexar o contrato ao lead legado ou substituir um contrato com falha. A migração preenche a categoria dos PDFs com extração preexistente.

As rotas e os alertas de reunião saem do CRM implantado. Os dados das reuniões existentes ficam no histórico. O worker deixa de consumir a fila de e-mails de reunião do CRM e pula as notificações pendentes desse fluxo. O histórico e o estado dessas notificações ficam preservados. A API genérica de agenda fica fora desse recorte. A aprovação versionada e o PDF final pertencem à US3.
