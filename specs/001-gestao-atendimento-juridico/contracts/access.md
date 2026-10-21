# Contratos de acesso — entrega inicial

Base `/api/v1`; JSON UTF-8 com nomes `camelCase`; timestamps ISO 8601 UTC; IDs opacos. São contratos de planejamento, a detalhar em OpenAPI durante a implementação. Cada rota requer teste de integração por verbo. Sessão com cookie `HttpOnly`, `Secure`, host-only; todo comando com cookie exige header CSRF validado explicitamente no servidor antes do handler, inclusive JSON e `DELETE`. O token inicial vem de endpoint anônimo de mesma origem e é renovado após login; o token CSRF não é credencial de autenticação. Cookies de dashboard e parceiros pertencem a origens distintas. Nunca retornar hash/token de autenticação, política interna ou segredo.

| Método e rota | Entrada → saída | Autorização e erro relevante | Spec |
| --- | --- | --- | --- |
| `POST /auth/login` | credenciais + header CSRF inicial → sessão e perfil mínimo; renovar token CSRF | Rate limit; 400 token/campos, 401 falha genérica | FR-001–004 |
| `POST /auth/logout` | sem corpo → 204; apaga sessão | 401 se sessão ausente; PWA apaga dados locais mesmo se chamada falhar | FR-048 |
| `GET /auth/session` | sem corpo → `{ userId, audience, permissionsVersion }` | 401; `Cache-Control: no-store` | FR-001–004, FR-048 |
| `GET /auth/csrf` | sem corpo → token CSRF inicial anônimo ou renovado após login | `no-store`; nunca cachear; não autentica por si | FR-003 |
| `GET /partners`, `POST /partners` | filtro/cadastro → lista ou recurso criado | administrador; 400/403/409 | FR-001–002 |
| `PATCH /partners/{id}` | estado/escopo → parceiro/revisão | administrador; 400/403/404/409 | FR-001–002 |
| `GET /users`, `POST /users` | filtro/cadastro → lista ou usuário criado | administrador; 400/403/409 | FR-001–003 |
| `PATCH /users/{id}` | estado/dados → usuário/revisão | administrador; 400/403/404/409 | FR-001–003 |
| `PUT /users/{id}/permissions` | ações concedidas + revisão esperada → concessões/revisão nova | rejeitar concessão além do escopo do parceiro; 400/403/409 | FR-002–005 |
| `GET /access/catalog` | sem corpo → módulos/ações visíveis ao administrador | 403 para não administrador | FR-002, FR-005 |

Modelos de contrato e listas documentais aprovadas usam rotas administrativas próprias no contrato inicial. Mudança de escopo incrementa `permissionsVersion`. Visibilidade de menu é dica de UI; cada comando/consulta revalida sessão, ação e recurso. Recurso de outro parceiro é 404 quando a existência também deve ser protegida. Erros de validação: HTTP 400 `ValidationProblemDetails` com `errors` por campo; autenticação 401; permissão 403; conflito 409; inesperado 500 `ProblemDetails` sem detalhes sensíveis. Não transformar expiração do resumo local em permissão de API.

O filtro/validação CSRF é explícito para `POST`, `PUT`, `PATCH` e `DELETE` autenticados por cookie, incluindo rotas JSON e upload. Token ausente, inválido ou pertencente à sessão anterior retorna 400 antes de mutação. O login valida o token anônimo para evitar login CSRF e emite nova proteção vinculada à sessão. Testes de integração exercitam cada verbo com token válido, ausente e inválido; a [proteção automática do ASP.NET Core 11](https://learn.microsoft.com/aspnet/core/security/anti-request-forgery?view=aspnetcore-11.0) sozinha não bloqueia endpoints JSON de Minimal API.

O catálogo do hospedeiro distingue as ações de IA para gerar ata, propor/selecionar modelo de pré-contrato e extrair dados documentais na evolução 1. A concessão por perfil é configurada pela administração, mas cada handler revalida a ação e o recurso antes de enviar conteúdo à integração. A chamada direta sem permissão retorna 403 sem processamento; os testes cobrem cada ação quando sua rota estiver disponível.
