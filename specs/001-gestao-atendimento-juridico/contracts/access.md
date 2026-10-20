# Contratos de acesso — entrega inicial

Base `/api/v1`; JSON UTF-8 com nomes `camelCase`; timestamps ISO 8601 UTC; IDs opacos. São contratos de planejamento, a detalhar em OpenAPI durante a implementação. Cada rota requer teste de integração por verbo. Sessão com cookie `HttpOnly`, `Secure`, host-only; comandos exigem header CSRF obtido por endpoint protegido. Cookies de dashboard e parceiros pertencem a origens distintas. Nunca retornar hash/token de autenticação, política interna ou segredo.

| Método e rota | Entrada → saída | Autorização e erro relevante | Spec |
| --- | --- | --- | --- |
| `POST /auth/login` | credenciais → sessão e perfil mínimo | Rate limit; 400 campos, 401 falha genérica | FR-001–004 |
| `POST /auth/logout` | sem corpo → 204; apaga sessão | 401 se sessão ausente; PWA apaga dados locais mesmo se chamada falhar | FR-048 |
| `GET /auth/session` | sem corpo → `{ userId, audience, permissionsVersion }` | 401; `Cache-Control: no-store` | FR-001–004, FR-048 |
| `GET /auth/csrf` | sem corpo → token CSRF de sessão | 401; `no-store` | FR-003 |
| `GET /partners`, `POST /partners` | filtro/cadastro → lista ou recurso criado | administrador; 400/403/409 | FR-001–002 |
| `PATCH /partners/{id}` | estado/escopo → parceiro/revisão | administrador; 400/403/404/409 | FR-001–002 |
| `GET /users`, `POST /users` | filtro/cadastro → lista ou usuário criado | administrador; 400/403/409 | FR-001–003 |
| `PATCH /users/{id}` | estado/dados → usuário/revisão | administrador; 400/403/404/409 | FR-001–003 |
| `PUT /users/{id}/permissions` | ações concedidas + revisão esperada → concessões/revisão nova | rejeitar concessão além do escopo do parceiro; 400/403/409 | FR-002–005 |
| `GET /access/catalog` | sem corpo → módulos/ações visíveis ao administrador | 403 para não administrador | FR-002, FR-005 |

Modelos de contrato e listas documentais aprovadas usam rotas administrativas próprias no contrato inicial. Mudança de escopo incrementa `permissionsVersion`. Visibilidade de menu é dica de UI; cada comando/consulta revalida sessão, ação e recurso. Recurso de outro parceiro é 404 quando a existência também deve ser protegida. Erros de validação: HTTP 400 `ValidationProblemDetails` com `errors` por campo; autenticação 401; permissão 403; conflito 409; inesperado 500 `ProblemDetails` sem detalhes sensíveis. Não transformar expiração do resumo local em permissão de API.
