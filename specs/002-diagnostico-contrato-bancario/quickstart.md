# Validação — Extração de contrato

Suba o ambiente isolado conforme [deploy/local/README.md](../../deploy/local/README.md), com worker e Storage privado. Envie um contrato sintético via [contrato HTTP](contracts/contract-extraction.md). Consulte como usuário interno até `ready_for_review` e compare o valor e a página com o PDF. Repita com uma página em imagem e com PDF textual. Para um campo ausente ou com valores divergentes, verifique a pendência. Com sessão de parceiro, confirme que a consulta interna é negada. Reenvie a mesma chave e confirme a preservação do registro e da operação.

Nas telas existentes, selecione o PDF ao cadastrar um lead como parceiro e marque **Este PDF é o contrato bancário**. No CRM interno, abra o atendimento, localize **PDFs vinculados** e use **Ver dados extraídos**. Durante o processamento, use **Atualizar dados extraídos** para consultar o estado novamente. Confira o valor e expanda a página de origem para ler a evidência.

O ambiente de teste deve conter somente arquivos sintéticos. A homologação da qualidade em contratos reais ocorre separadamente, em ambiente autorizado.

## Evidências de 2026-11-27

- Builds locais da API, do worker e dos dois clientes Blazor aprovados.
- PostgreSQL 16 descartável recebeu a migração. Passaram 12 testes HTTP de documentos e 11 testes unitários do módulo, com cobertura de categorização, limites de tamanho, idempotência, autorização, dados pendentes e evidências.
- No teste de ponta a ponta do worker, o armazenamento HTTP de teste forneceu um PDF misto sintético. O worker leu o valor na página 1, reconheceu em português o número do contrato na imagem da página 2 e gravou ambos em `ready_for_review` na primeira tentativa.
- A imagem Docker e o teste em navegador ficam pendentes. O Colima local retornou erro de entrada e saída ao criar o diretório de build e ao iniciar o PostgreSQL descartável. A alternativa local validou o banco e a execução do OCR, com armazenamento HTTP simulado. A VPS e o Supabase de produção não foram utilizados nessa validação.
