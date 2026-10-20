<!--
Sync Impact Report
- Version change: template without version -> 1.0.0 (initial ratification).
- Modified principles: five generic template placeholders -> eight project principles.
- Added sections: Restrições técnicas; Fluxo de desenvolvimento e qualidade.
- Removed sections: none; generic placeholder content was replaced.
- Follow-up TODOs: none.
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

## Restrições técnicas

- O alvo da aplicação é .NET 11, com Blazor para a interface, Minimal API para HTTP,
  Entity Framework Core para persistência e xUnit para testes.
- O ambiente atual usa o SDK .NET 11 RC2. Enquanto a versão utilizada for prévia,
  o SDK e os pacotes compatíveis DEVEM ser fixados e verificados no build e nos testes;
  a migração para outra versão DEVE ser deliberada e registrada.
- Soluções .NET novas DEVEM usar o formato `.slnx`.
- A convenção global de Vertical Slice em
  `/Users/banana/.codex/memories/vertical-slice-conventions.md` é a fonte para
  composição das fatias e conteúdo obrigatório do `architecture.md` por feature.
  Esta constituição registra apenas as escolhas específicas do Justina.
- Este documento NÃO define funcionalidades, regras de negócio, permissões de papéis,
  idioma do produto ou provedor de banco. Esses pontos DEVEM ser definidos nos
  artefatos da feature ou em decisão técnica quando se tornarem necessários.

## Fluxo de desenvolvimento e qualidade

- `spec.md` DEVE descrever comportamento observável e critérios de aceite sem inventar
  regras de negócio. `architecture.md` DEVE registrar limites, contratos, dados,
  segurança, falhas e decisões técnicas da feature; `plan.md` e `tasks.md` DEVEM
  permanecer coerentes com ambos.
- Cada mudança DEVE passar por uma checagem de conformidade com esta constituição,
  build e testes proporcionais ao risco antes de ser considerada concluída. Falhas
  ou verificações não executadas DEVEM ser relatadas sem declarar sucesso.
- O fluxo de branches, commits, push e PR segue a convenção global em
  `/Users/banana/.codex/memories/gitflow.md`, salvo regra explícita do repositório.
  A abertura de PR continua a cargo do usuário, exceto quando ele pedir sua criação.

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

**Version**: 1.0.0 | **Ratified**: 2026-10-20 | **Last Amended**: 2026-10-20
