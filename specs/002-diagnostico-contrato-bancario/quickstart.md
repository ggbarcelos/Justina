# Validação — Extração de contrato

Suba o ambiente isolado conforme [deploy/local/README.md](../../deploy/local/README.md), com worker e Storage privado. Envie um contrato sintético via [contrato HTTP](contracts/contract-extraction.md). Consulte como usuário interno até `ready_for_review` e compare o valor e a página com o PDF. Repita com uma página em imagem e com PDF textual. Para um campo ausente ou com valores divergentes, verifique a pendência. Com sessão de parceiro, confirme que a consulta interna é negada. Reenvie a mesma chave e confirme a preservação do registro e da operação.

No Portal do Parceiro, abra **CRM → Cadastrar lead** e preencha os dados obrigatórios. Em **Documentos para análise**, selecione **Contrato bancário** e, se aplicável, **Extratos bancários** e **Outros documentos**. Teste o envio só com extrato e confirme que a tela solicita o contrato e preserva os dados. Adicione o contrato, conclua o cadastro e acompanhe a extração no quadro.

No Dashboard, abra **CRM** e confira os mesmos estados. Um lead legado sem contrato aparece em **Com pendência** e pode recebê-lo no Portal. No cartão, use **Ver extração** para abrir o espelho completo do contrato mais recente. A mesma ação em **PDFs vinculados** abre o contrato escolhido. Expanda a evidência de um campo para consultar o trecho e abrir a página original do PDF. Os quadros deixam de oferecer agendamento, encaminhamento e confirmação de reunião.

O ambiente de teste deve conter somente arquivos sintéticos. A homologação da qualidade em contratos reais ocorre separadamente, em ambiente autorizado.

## Evidências de 2026-11-27

- Builds locais da API, do worker e dos dois clientes Blazor aprovados.
- PostgreSQL 16 descartável recebeu a migração. Passaram 12 testes HTTP de documentos e 11 testes unitários do módulo, com cobertura de categorização, limites de tamanho, idempotência, autorização, dados pendentes e evidências.
- No teste de ponta a ponta do worker, o armazenamento HTTP de teste forneceu um PDF misto sintético. O worker leu o valor na página 1, reconheceu em português o número do contrato na imagem da página 2 e gravou ambos em `ready_for_review` na primeira tentativa.
- A imagem Docker e o teste em navegador ficam pendentes. O Colima local retornou erro de entrada e saída ao criar o diretório de build e ao iniciar o PostgreSQL descartável. A alternativa local validou o banco e a execução do OCR, com armazenamento HTTP simulado. A VPS e o Supabase de produção não foram utilizados nessa validação.

## Validação do cadastro e dos Kanbans

- A solução compilou. Passaram 199 testes unitários, 52 testes HTTP com PostgreSQL 16 descartável e cinco testes no Edge. O teste de cadastro cobriu contrato ausente, falha parcial de Storage, reenvio idempotente, categorias e isolamento entre parceiros. O navegador cobriu os dois quadros em desktop e celular e o bloqueio do cadastro feito apenas com extrato.
- Os testes HTTP usaram transporte de Storage simulado. O fluxo Docker completo falhou ao ler a imagem local do Storage. A validação na VPS permanece pendente.


## Validação da leitura por página

- Use um contrato sintético com cabeçalho digital e um quadro escaneado na mesma página. Confira o número, o valor, os juros, o indexador e o prazo em **Ver extração**. Compare a página e a evidência com o PDF. Repita com um contrato que tenha uma página inteiramente digitalizada.
- No mesmo PDF sintético híbrido, a implementação anterior identificou 1 dos 9 campos esperados. A nova identificou os 9 com a página correta. O teste com uma página inteiramente digitalizada recuperou os dois campos esperados.
- A solução compilou. Passaram 203 testes unitários e 13 testes HTTP com PostgreSQL descartável e Storage simulado. O Docker local falhou ao ler um blob de imagem. A verificação com contratos reais e a publicação na VPS permanecem pendentes.
- A leitura aprimorada roda em novas extrações. Resultados já gravados preservam suas evidências.


## Conferir e corrigir o espelho

No Dashboard, entre no CRM e abra **Ver extração** em um cartão com contrato. Confira os campos agrupados e localize um que precise de complemento. Use **Editar**, informe o valor e a fonte consultada e salve o campo. Reabra a página e confira a revisão gravada. Em um campo que veio do OCR, expanda **Ver valor original e evidência** depois de editá-lo.

Em **Propostas para conferência no contrato**, expanda **Ver trecho do contrato** para comparar as evidências no PDF. Marque uma ou mais propostas do mesmo campo e clique em **Usar texto selecionado**. Confira o texto e as páginas preenchidos no editor, ajuste se precisar e clique em **Salvar campo**. Confira o valor na revisão após recarregar a página. Repita a seleção e use **Cancelar** para verificar que o valor salvo permanece.

Para testar **Analisar com IA**, configure a chave do OpenRouter e associe um modelo à ação **extracao-dados-bancarios** no ambiente de teste. A opção **Habilitar teste** controla a demonstração administrativa. Use um contrato sintético com propostas de natureza diferente para o mesmo campo e outro com itens complementares em garantias ou avalistas. Confira o texto sugerido e as páginas, ajuste se necessário e salve. Em caso de divergência sem evidência suficiente, confira a mensagem e use o preenchimento manual.

Em 2026-12-02, passaram 306 testes unitários, 14 testes HTTP de documentos com PostgreSQL 16 descartável e dois cenários no Edge. A validação usou o OpenRouter simulado e confirmou a seleção de evidências, o registro do uso, a recusa de operação repetida e a aplicação somente após salvar. A execução com o modelo real no ambiente de teste permanece pendente.

Na correção do HTTP 503, o teste de integração reproduziu a falha com **Habilitar teste** desligado. Após a correção, passaram os 14 testes HTTP de documentos e os dois cenários no Edge, que também confirmaram a mensagem específica para falta de modelo.

Em 2026-12-02, a compilação do Dashboard e dois cenários Playwright no Edge passaram com respostas HTTP sintéticas, em larguras de 1.440 e 390 pixels. Os cenários cobriram seleção única e múltipla, fonte sugerida, cancelamento, ajuste manual do texto e leitura da revisão após recarregar.

Na mesma tela, abra um link de **Dados essenciais pendentes para análise**. Para confirmar juros sem indexador, preencha **Regime dos juros** com `Taxa fixa` e informe a página ou cláusula que comprova o regime. Quando o contrato informar um índice, registre-o em **Indexador variável** com a fonte. Confira que correções sem fonte mantêm o dado pendente ou são rejeitadas e que **Dados essenciais com fonte** aparece após resolver todas as pendências essenciais.


A compilação, 203 testes unitários, 13 testes HTTP com PostgreSQL descartável e dois cenários no Edge passaram. A checagem HTTP confirmou a preservação da extração, a versão esperada e a recusa de edição pelo parceiro. O teste de interface percorreu o cartão, a evidência, a edição com fonte e a reabertura em desktop e celular. A verificação na VPS requer a publicação da migração e dos aplicativos.

## Confirmar e publicar a revisão

Com um contrato sintético em **Em revisão**, confira os dados essenciais e clique em **Concluir revisão**. Verifique **Revisão concluída** nos quadros interno e parceiro. No portal, abra **Ver revisão** e compare os valores. Teste o acesso com outra parceria e confirme que apenas o administrador interno vê e pode usar **Excluir**.

A migração `20261202150000_CompleteContractReview` foi aplicada no PostgreSQL 16 descartável. Passaram 306 testes unitários, 29 testes HTTP de documentos e autorização e quatro cenários no Edge a 1440 e 390 pixels. Os testes usaram contratos sintéticos e respostas simuladas dos serviços externos.
