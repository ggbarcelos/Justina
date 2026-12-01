# Arquitetura — Extração de dados contratuais

[Especificação](spec.md) · [Constituição](../../.specify/memory/constitution.md)

Convenção de referência em `~/.codex/memories/vertical-slice-conventions.md`.

| Fatia | Entrada | Dados e resultado |
| --- | --- | --- |
| Registrar lead parceiro | `POST /api/v1/leads` multipart | O contrato obrigatório, os extratos e os demais PDFs são recebidos na mesma operação. A API confere as permissões de cadastro e envio do parceiro da sessão. |
| Registrar contrato para extração | Cadastro parceiro ou PDF vinculado a atendimento existente | O identificador do documento e a operação pendente são persistidos juntos. A categoria do PDF identifica a fonte da extração. |
| Acompanhar análise | Consultas existentes de fila e detalhe | O estado do contrato mais recente vai aos Kanbans autorizados. No Portal, leads anteriores sem contrato ficam em **Com pendência** e mantêm a opção de anexar o PDF. Os cartões em extração mostram que o trabalho continua em segundo plano. No Dashboard, a etapa **Aguardando contrato** continua disponível. |
| Processar contrato | Worker existente com serviço hospedado dedicado | A tabela `justina.contract_extractions` possui uma linha por documento. A concessão da execução expira e outra instância pode retomar. Somente a tentativa atual pode publicar. |
| Consultar dados contratuais | Página de extração a partir do cartão do CRM interno ou dos PDFs do atendimento | Mostra o espelho completo com valores extraídos, evidências e pendências. A entrada pelo cartão resolve o contrato mais recente. |
| Corrigir ou complementar um campo | Atualização interna por atendimento e documento, com a versão esperada | Cada salvamento cria uma revisão com autoria, data, valor e fonte informada. O resultado original permanece na página e o servidor conserva as revisões anteriores. |

O worker copia o PDF privado para um diretório temporário exclusivo, confere o hash e prepara o texto de todas as páginas antes de identificar os campos. O Poppler recupera o texto nativo com o layout e identifica imagens relevantes na página. Páginas com essas imagens ou com texto insuficiente também passam pelo Tesseract em português, com detecção de orientação. O extrator conserva as duas leituras e consulta rótulos, células alinhadas, linhas seguintes e cláusulas explícitas. Valores equivalentes convergem para uma única evidência. Valores distintos sem contexto suficiente permanecem pendentes. Juros e periodicidade são associados na mesma evidência. Um saldo datado é exibido como histórico quando a data-base é anterior à extração.

A transcrição completa fica na memória e nos arquivos temporários do worker durante o processamento. Só os campos selecionados, suas páginas e os trechos de evidência seguem para o registro privado. O worker continua usando limites de páginas, tamanho e tempo de execução. Trechos do contrato e erros brutos dos processos ficam fora dos logs.

A instrução enviada ao modelo enumera os campos do espelho, incluindo periodicidade, taxa anual e datas, e pede busca por sinônimos e em tabelas. Ela não autoriza cálculos ou diagnósticos: cada proposta continua exigindo valor e evidência literais na página e permanece sujeita à conferência humana. O prompt configurado pelo administrador continua compondo a solicitação.

O modelo recebe versões distintas do texto por página, sem duplicar OCR idêntico ao texto nativo. A instrução pede uma conferência de cobertura antes da resposta e diferencia juros remuneratórios, juros de mora e CET. Em uma resposta JSON válida, itens incompletos não descartam os demais. Diferenças de espaços ou quebras de linha não provocam um conflito entre valores equivalentes. Valores efetivamente divergentes continuam pendentes.

Para contratos anexados por parceiros, após OCR o worker consulta a ação `extracao-dados-bancarios` e envia o texto das páginas ao modelo configurado no OpenRouter. A permissão específica `ai/document/extract` deve estar concedida ao contato e dentro do escopo do parceiro; ambos são revalidados imediatamente antes do envio. O vínculo ao atendimento também é conferido. A chamada exige provedores com retenção zero, sem coleta e sem fallback, limita o conteúdo e registra o custo informado pelo provedor. Cada documento recebe no máximo uma tentativa automática paga; uma resposta incerta não é reenviada automaticamente. O modelo retorna propostas para revisão, com página e trecho literal. A validação só aceita valores presentes na evidência e evidências encontradas no texto ou OCR da página; divergências ficam pendentes. Não há leitura visual pela IA nem envio da planilha. Anexos internos mantêm a extração local.

A revisão interna apresenta os campos preenchidos e pendentes, permite complementar ou corrigir cada valor e conserva a evidência original. Quando a tentativa não passou da verificação de permissão ou configuração e não existe registro de chamada à IA, um usuário interno autorizado pode reenfileirar o contrato mais recente após corrigir a pendência. Revisões manuais são preservadas. Chamadas com cobrança possivelmente iniciada não são reenviadas por essa ação. A validação de evidências ignora diferenças de espaços e quebras de linha, mantendo a exigência de que o trecho e o valor estejam presentes no texto da página.

Em `ready_for_review`, o resultado persiste os campos e suas evidências como JSON estruturado na tabela, junto ao estado e aos metadados de execução. O lote de campos faz parte de uma versão documental imutável. A aprovação e a emissão do PDF pertencem à fatia seguinte. As duas pendências de homologação e transição da especificação continuam abertas e precedem a substituição do CRM em produção.


O cadastro grava o lead, o atendimento, os metadados e a operação de extração em uma transação. As reservas de limpeza do Storage são confirmadas em uma conexão separada antes do envio e travadas na transação que publica os documentos. Um envio parcial deixa apenas reservas de limpeza. Repetições com a mesma chave, autoria e conteúdo retornam o cadastro existente. O parceiro pode anexar o contrato ao lead legado ou substituir um contrato com falha. A migração preenche a categoria dos PDFs com extração preexistente.

As rotas e os alertas de reunião saem do CRM implantado. Os dados das reuniões existentes ficam no histórico. O worker deixa de consumir a fila de e-mails de reunião do CRM e pula as notificações pendentes desse fluxo. O histórico e o estado dessas notificações ficam preservados. A API genérica de agenda fica fora desse recorte. A aprovação versionada e o PDF final pertencem à US3.


A revisão usa a autorização interna já aplicada à extração e aos PDFs. O contrato mais recente aceita correções quando o processamento termina. Os contratos anteriores ficam disponíveis para consulta. A chave composta de documento e revisão impede duas gravações sobre a mesma versão. O painel apresenta os campos do espelho e mantém os trechos originais junto de cada valor corrigido.
