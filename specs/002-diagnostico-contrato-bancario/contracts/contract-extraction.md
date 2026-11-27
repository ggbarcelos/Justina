# Contrato HTTP — Extração de contrato

- `POST /api/v1/attendances/{attendanceId}/documents` aceita o campo multipart opcional `kind=bank_contract`. O campo `file`, o cabeçalho `Idempotency-Key`, a sessão, as permissões e o CSRF seguem o contrato de documentos. O limite padrão é 25 MiB para o contrato e 10 MiB para os demais documentos. A resposta 201 confirma que o documento e a solicitação de extração foram registrados.
- `GET /api/v1/attendances/{attendanceId}/documents/{documentId}/contract-extraction` é restrito a usuários internos com acesso a leads e documentos. Responde com identificadores, estado, código seguro de falha, campos extraídos e chaves pendentes. Sem sessão válida, 401. Sem acesso, 403. Se o documento não estiver associado ao atendimento, não houver extração ou o atendimento estiver excluído, 404.


- O GET também retorna a revisão vigente em `review` e a disponibilidade de edição em `canEdit`. A revisão zero representa um contrato ainda sem edição manual.
- `PUT /api/v1/attendances/{attendanceId}/documents/{documentId}/contract-extraction/review` salva um campo com `expectedRevision`, `key`, `value` e `source` opcional. A sessão e o CSRF são obrigatórios. Um valor em branco deixa o campo a conferir e preserva a leitura original como evidência. A resposta contém a revisão vigente. A versão esperada desatualizada, o contrato anterior ou a extração em andamento devolvem 409. A gravação exige o mesmo acesso interno da consulta e valida os limites de texto.
