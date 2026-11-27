# Dados — Extração de contrato

`contract_extractions` usa o ID do documento como chave e FK. O documento pertence ao atendimento e mantém o hash do PDF original. A linha guarda estado, número da tentativa, expiração da concessão, eventual código de falha e resultado JSON. Cada campo extraído usa uma chave estável, valor original, página numerada a partir de um e trecho de evidência. Campos de encaminhamento e valores sem evidência explícita ficam pendentes.

Transições admissíveis neste incremento incluem `pending → processing → ready_for_review` ou `failed`. Uma concessão expirada volta a ser elegível até o limite de tentativas. Uma tentativa anterior não pode sobrescrever o resultado publicado por uma tentativa mais recente.
