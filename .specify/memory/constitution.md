<!--
Sync Impact Report
- Version change: 1.3.0 -> 1.3.1 (.NET 11 GA migration and pinned package policy).
- Modified principles: none.
- Added principles: X. Incrementos testáveis pelo usuário.
- Modified sections: Restrições técnicas.
- Added sections: none.
- Removed sections: none.
- Follow-up TODOs: entregar primeiro a fatia testável de gestão de usuários e cadastro de parceiros descrita na US1.
-->
# Constituição do Justina

## Core Principles

### I. Organização por Vertical Slice

O código de negócio DEVE ser organizado por capacidade e caso de uso, mantendo próximos
entrada, contratos, validação, autorização, execução, persistência específica e testes.
Uma feature NÃO DEVE depender diretamente de handlers de outra feature. Mecanismos
compartilhados DEVEM ter consumidores identificados e não podem virar depósito de regras
de negócio. Cada feature DEVE manter `specs/<feature>/architecture.md` coerente com
`spec.md`, `plan.md` e `tasks.md`, conforme a convenção global de Vertical Slice.
Essa organização torna as mudanças localizáveis e preserva fronteiras explícitas.

### II. Limites claros entre UI, HTTP e aplicação

Componentes Blazor e endpoints Minimal API DEVEM cuidar da interação, dos contratos
de entrada e saída e da delegação do caso de uso. Eles NÃO DEVEM conter regras de
negócio nem acessar `DbContext`, SQL ou infraestrutura de persistência diretamente.
Cada endpoint DEVE chamar um handler ou serviço de aplicação correspondente; esse
handler pode ser uma classe simples da própria fatia e DEVE concentrar a orquestração
do caso de uso. Regras e invariantes de negócio DEVEM ficar em código de domínio ou
em funções de aplicação testáveis, fora do handler HTTP. Chamadas diretas são o padrão;
mediadores e camadas adicionais exigem uma necessidade documentada. Contratos entre
Blazor e API DEVEM ser explícitos, e código executado no cliente NÃO DEVE receber
segredos ou acesso ao banco. Isso permite testar o comportamento sem acoplar a regra
ao transporte.

### III. Persistência isolada com Entity Framework Core

O acesso a dados DEVE usar Entity Framework Core dentro dos limites de aplicação e
persistência de cada fatia. Consultas, comandos, transações e migrações DEVEM ter
responsabilidade definida; SQL bruto e detalhes do provedor NÃO DEVEM se espalhar
pela UI, pelos endpoints ou pelo domínio. Dependências específicas do provedor DEVEM
ficar isoladas e ser registradas no `architecture.md` ou em ADR, com testes adequados;
trocar de provedor requer validar diferenças de comportamento e migrações. NÃO DEVE
ser criado repositório genérico apenas para encapsular `DbContext`. Essa separação
preserva a opção de evoluir a persistência sem prometer portabilidade automática.
No Justina, a integração com o banco de dados e o armazenamento de arquivos do
Supabase DEVE permanecer na infraestrutura do projeto hospedeiro, fora da UI, dos
endpoints e de núcleos reutilizáveis.

### IV. Contratos HTTP, validação e falhas previsíveis

Entradas externas DEVEM ser validadas antes da execução do caso de uso. A API DEVE
devolver falhas de validação com HTTP 400 e `ProblemDetails` ou
`ValidationProblemDetails`, incluindo erros por campo quando aplicável. Outros erros
DEVEM usar códigos HTTP coerentes com o contrato documentado; exceções inesperadas
NÃO DEVEM expor stack trace, segredo ou detalhes internos ao cliente. Contratos de
requisição e resposta DEVEM ser explícitos e não DEVEM expor entidades do EF Core
diretamente. Autorização DEVE ser aplicada na fronteira apropriada e verificada no
caso de uso quando a regra depender do recurso acessado. Isso mantém a API estável,
compreensível e segura.

### V. Testes proporcionais ao comportamento

Cada regra ou invariante de negócio introduzida DEVE ter teste unitário com xUnit,
cobrindo comportamento relevante e casos de falha. Cada combinação de rota e verbo
HTTP DEVE ter ao menos um teste de integração que atravesse o pipeline real da API;
caminhos de validação, autorização e persistência DEVEM ser cobertos quando relevantes
ao contrato. Comportamentos interativos de Blazor DEVEM ter testes no nível adequado
quando carregarem decisão ou risco observável. Testes de persistência que dependam de
semântica relacional DEVEM usar um banco relacional de teste; o provedor InMemory não
substitui essa verificação. O objetivo é demonstrar comportamento, não espelhar a
implementação.
As integrações com Supabase DEVEM ter testes que exercitem persistência real e o
envio e a recuperação de documentos em um ambiente de teste isolado da produção.
Dados e credenciais de produção NÃO DEVEM ser usados nesses testes.

### VI. Simplicidade e dependências justificadas

Uma nova biblioteca, framework, abstração transversal ou divisão em projeto DEVE
resolver uma necessidade concreta registrada na arquitetura da feature ou em ADR,
com custo de manutenção considerado. A implementação DEVE começar pela forma mais
simples que respeite as fronteiras estabelecidas. CQRS completo, mediador, eventos e
camadas adicionais NÃO SÃO requisitos da arquitetura Vertical Slice. Isso evita
complexidade sem benefício verificável.

### VII. Segurança, observabilidade e experiência consistente

Segredos e dados sensíveis NÃO DEVEM aparecer em código cliente, logs ou respostas
de erro. Operações relevantes DEVEM produzir logs estruturados e informação suficiente
para diagnosticar falhas, sem vazar conteúdo sensível. Interfaces Blazor DEVEM oferecer
estados de carregamento, erro e sucesso compreensíveis e atender aos critérios de
acessibilidade definidos para a feature. Textos voltados ao usuário DEVEM ser
separados dos identificadores técnicos e seguir o idioma definido na especificação.
Essas regras tornam falhas diagnosticáveis e a aplicação utilizável.

### VIII. Convenções e rastreabilidade

Identificadores de código, nomes de classes e arquivos DEVEM usar inglês e refletir
o caso de uso. Commits DEVEM seguir `tipo(escopo): descrição` e referenciar o ID da
task ou issue quando existir. Decisões técnicas duradouras e exceções a estes
princípios DEVEM ser registradas em `architecture.md` ou ADR, com motivo, alcance e
condição de revisão. Isso preserva consistência e permite entender por que uma
exceção foi adotada.

### IX. Administração de usuários reutilizável e integrada ao produto

O sistema de administração de usuários, permissões e habilitação de módulos DEVE ser
independente das regras, entidades, nomes de módulos e infraestrutura exclusivos do
Justina. Seu núcleo DEVE expor contratos e pontos de configuração ou adaptação que
permitam integrá-lo a outros projetos sem alterar seu código de negócio. O projeto
hospedeiro DEVE fornecer por configuração ou adaptadores as políticas, os módulos e
as integrações que lhe são próprios; dependências no sentido inverso NÃO DEVEM ser
introduzidas. A interface administrativa DEVE consumir os tokens, recursos e
componentes visuais do projeto hospedeiro para reproduzir sua identidade visual,
sem exigir uma cópia ou alteração do núcleo para cada projeto. A portabilidade e a
aderência visual DEVEM ser verificadas em uma integração de referência além do
Justina. A integração do Justina com Supabase DEVE ser fornecida pelo projeto
hospedeiro, sem criar dependência do núcleo reutilizável com esse provedor. Essas
fronteiras permitem reutilização sem impor uma aparência, infraestrutura ou política
de acesso única aos produtos que adotarem o sistema.

### X. Incrementos testáveis pelo usuário

Cada capacidade que possa ser exercitada de ponta a ponta DEVE poder ser liberada
para teste do usuário assim que seu próprio escopo estiver utilizável, sem esperar
por funcionalidades posteriores ou pelo aceite global da história. Só pode receber
o marcador **Pronto para teste do usuário** quando o fluxo incluído funcionar em um
ambiente identificável, os testes automatizados pertinentes passarem e o
`quickstart.md` explicar como iniciar, acessar e percorrer os cenários. O registro
DEVE indicar escopo incluído, itens ainda fora do teste, branch e commit ou endereço
do ambiente, evidências de validação, limitações conhecidas e data. O marcador não
equivale a tarefa concluída, história aceita ou gate externo aprovado: esses estados
continuam dependentes de seus próprios critérios e evidências. Quando um incremento
receber esse marcador pela primeira vez, o usuário DEVE ser avisado com instruções
práticas para testá-lo; incrementos testáveis seguintes também DEVEM gerar aviso,
sem repetir avisos enquanto o escopo não mudar.

## Restrições técnicas

- O alvo da aplicação é .NET 11, com Blazor para a interface, Minimal API para HTTP,
  Entity Framework Core para persistência e xUnit para testes.
- O ambiente usa o SDK .NET 11 GA, fixado na versão exata `11.0.100` em `global.json`,
  com pré-lançamentos desabilitados. Pacotes ASP.NET Core DEVEM acompanhar a versão
  estável `11.0.0`. EF Core e providers DEVEM usar versões mutuamente compatíveis e
  permanecer fixados. Como a última prévia do provider
  `Npgsql.EntityFrameworkCore.PostgreSQL` (`11.0.0-rc.3`) exige exatamente EF Core
  RC3, a família de pacotes EF Core permanece nessa versão até a publicação de um
  provider estável; então ambas devem ser reavaliadas e atualizadas em conjunto.
- Soluções .NET novas DEVEM usar o formato `.slnx`.
- Em produção, o Justina DEVE usar o banco de dados e o armazenamento de arquivos do
  Supabase para dados da aplicação e documentos anexados. Buckets, políticas de
  acesso, migrações e credenciais DEVEM ser definidos nos artefatos técnicos da
  feature ou em ADR e mantidos separados por ambiente.
- A aplicação e os serviços executados localmente DEVEM ter imagens e orquestração
  Docker reproduzíveis. Todos os testes automatizados DEVEM poder ser
  executados localmente por comandos documentados que usem Docker, com serviços de
  teste isolados e sem exigir recursos de produção.
- A convenção global de Vertical Slice em
  `/Users/banana/.codex/memories/vertical-slice-conventions.md` é a fonte para
  composição das fatias e conteúdo obrigatório do `architecture.md` por feature.
  Esta constituição registra apenas as escolhas específicas do Justina.
- Este documento NÃO define funcionalidades, regras de negócio, permissões de papéis
  ou idioma do produto. Esses pontos DEVEM ser definidos nos artefatos da feature
  quando se tornarem necessários.

## Fluxo de desenvolvimento e qualidade

- `spec.md` DEVE descrever comportamento observável e critérios de aceite sem inventar
  regras de negócio. `architecture.md` DEVE registrar limites, contratos, dados,
  segurança, falhas e decisões técnicas da feature; `plan.md` e `tasks.md` DEVEM
  permanecer coerentes com ambos.
- Cada mudança DEVE passar por uma checagem de conformidade com esta constituição,
  build e testes proporcionais ao risco antes de ser considerada concluída. Falhas
  ou verificações não executadas DEVEM ser relatadas sem declarar sucesso.
- O fluxo local em Docker DEVE executar a suíte automatizada completa e informar
  falhas com código de saída diferente de zero; o comando e os pré-requisitos DEVEM
  constar da documentação do projeto. Testes integrados ao Supabase DEVEM poder ser
  iniciados localmente pelo mesmo fluxo, contra uma instância local ou um projeto
  Supabase de teste dedicado, com configuração e dados separados da produção.
- O fluxo de branches, commits, push e PR segue a convenção global em
  `/Users/banana/.codex/memories/gitflow.md`, salvo regra explícita do repositório.
  A abertura de PR continua a cargo do usuário, exceto quando ele pedir sua criação.
- O estado de teste do usuário DEVE ser registrado no `quickstart.md` da feature,
  sem marcar tarefas como concluídas nem alterar status remotos para simular aceite.
  A verificação recorrente do repositório DEVE avisar neste chat quando identificar
  um novo incremento testável; quando nada mudar, deve permanecer silenciosa. O
  primeiro incremento acompanhado é a gestão de usuários da US1, começando pelo
  cadastro de parceiros, sem incluir os fluxos comerciais ou jurídicos posteriores.

## Governance

Esta constituição governa as decisões técnicas deste repositório. Instruções
explícitas do usuário têm precedência; em caso de conflito com a convenção global,
a exceção local DEVE ser registrada com justificativa. Toda proposta de alteração
DEVE indicar o princípio afetado, motivo, impacto nos artefatos existentes e eventual
plano de migração. Revisões de spec, plano, tasks e código DEVEM verificar a
conformidade e apontar exceções documentadas antes de aceitar a entrega.

A versão segue SemVer: MAJOR para remoção ou redefinição incompatível de princípios,
MINOR para novo princípio ou expansão material e PATCH para esclarecimento sem mudança
normativa. A data de alteração DEVE ser atualizada em cada emenda; a data de
ratificação original permanece. Regras de negócio e decisões de implementação de
uma feature não alteram esta constituição por si só.

**Version**: 1.3.1 | **Ratified**: 2026-10-20 | **Last Amended**: 2026-11-10
