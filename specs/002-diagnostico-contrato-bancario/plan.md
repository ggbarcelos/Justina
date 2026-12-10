# Plano de implementação — Diagnóstico de contrato bancário

## Incremento atual

Entregar a extração e o registro contratual da US2 (FR-003, FR-004, FR-009 e FR-010), com identificação do PDF no cadastro parceiro existente e consulta autorizada no detalhe interno. O cadastro obrigatório em uma única operação, a revisão, o PDF e a transição do Kanban pertencem aos incrementos seguintes.

## Contexto técnico e conformidade

- .NET 11, EF Core e PostgreSQL conforme a constituição. A API coordena o envio privativo já existente e a persistência; o worker Docker consome o trabalho da tabela.
- Poppler e Tesseract em português, instalados apenas na imagem do worker. Cada contrato é processado em segundo plano. A publicação do resultado exige a mesma tentativa que reservou o trabalho.
- A nova tabela fica no schema `justina`. Os arquivos permanecem no Storage privado. O resultado é consultável pela API interna, com as mesmas concessões de leitura dos documentos.
- O plano respeita os limites, segurança e testes da [constituição](../../.specify/memory/constitution.md). Veja a [arquitetura](architecture.md), [validação](quickstart.md) e [contrato HTTP](contracts/contract-extraction.md).


## Melhoria da extração

A leitura por página combina texto nativo e OCR em páginas com imagens relevantes. A identificação usa rótulos e contexto contratual em um segundo passo. Preserva a evidência, mantém divergências para revisão e reaproveita a operação existente no worker e o formato de resposta da API. A transcrição integral é temporária.

O worker registra em cada campo se sua evidência consta no texto nativo, no OCR e em uma proposta aceita pelo validador da IA. A API reaproveita o JSON de resultado para retornar contagens de cobertura, aceitação e campos acrescentados pela IA, sem armazenar transcrição ou exigir migração. A tela identifica os percentuais como participação, pois as fontes podem se sobrepor e o sistema ainda não compara os dados com o resultado confirmado pela revisão humana.

Se faltar um dado essencial (FR-004c), o worker tenta a ordem original de leitura e recortes das páginas iniciais. O extrator busca qualificação das partes, quadro financeiro, cláusula de encargos e cronograma. Na revisão, a API recalcula as pendências sobre a versão do PDF e as correções com fonte. O critério para futura aprovação é a completude dos essenciais, seguida da ação explícita descrita em FR-005.


## Conferência dos dados

A ação do cartão abre a extração do contrato mais recente. O detalhe do atendimento também permite consultar versões anteriores pelo PDF vinculado. A página reúne os campos das duas abas do espelho e grava correções pontuais em revisões com autoria e fonte.

Na conferência das propostas, o Dashboard preenche o editor existente com os valores marcados e as páginas correspondentes. A gravação usa a mesma operação de revisão por campo.

A análise solicitada na revisão usa o modelo configurado para extração e um prompt próprio de conferência. A API carrega as evidências selecionadas, valida as referências e carrega o texto fundamentado no mesmo editor de revisão.

A confirmação acrescenta uma revisão final e publica os campos contratuais para consulta da própria parceria. O deploy aplica a migração pelo serviço existente antes de iniciar a API. A exclusão lógica exige administrador interno, versão atual do atendimento e confirmação no quadro.
