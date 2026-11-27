# Arquitetura — Extração de dados contratuais

[Especificação](spec.md) · [Constituição](../../.specify/memory/constitution.md)

Convenção de referência em `~/.codex/memories/vertical-slice-conventions.md`.

| Fatia | Entrada | Dados e resultado |
| --- | --- | --- |
| Registrar contrato para extração | Envio privado de PDF com tipo explícito | O identificador do documento e a operação pendente são persistidos juntos. O hash de idempotência distingue a categoria do envio. |
| Processar contrato | Worker existente com serviço hospedado dedicado | A tabela `justina.contract_extractions` possui uma linha por documento. A concessão da execução expira e outra instância pode retomar. Somente a tentativa atual pode publicar. |
| Consultar dados contratuais | Consulta interna por atendimento e documento | Estado da extração, dados em campos estáveis, página e evidência. Campo ausente ou ambíguo fica em branco; decisões de revisão continuam reservadas à equipe. |

O worker copia o arquivo privado para um diretório temporário exclusivo, verifica o hash e lê cada página com Poppler. Quando a camada textual estiver ausente ou claramente degradada, renderiza a página e executa Tesseract. As ferramentas recebem caminhos internos e têm limites de execução. O PDF original fica intocado. Trechos do contrato e erros brutos dos processos ficam fora dos logs. O processamento passa pelo EF Core e usa chamadas diretas, sem nova biblioteca .NET.

Em `ready_for_review`, o resultado persiste os campos e suas evidências como JSON estruturado na tabela, junto ao estado e aos metadados de execução. O lote de campos faz parte de uma versão documental imutável. A aprovação e as correções versionadas do diagnóstico serão introduzidas na fatia correspondente. As duas pendências de homologação e transição da especificação continuam abertas e precedem a substituição do CRM em produção.
