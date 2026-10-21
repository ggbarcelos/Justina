# Local Docker environments

This folder contains isolated development and test stacks. Generated credentials are local-only and must never be reused outside these environments.

## Prepare an environment

Create credentials once per environment. The helper refuses to overwrite an existing environment or its generated certificates.

```sh
sh deploy/local/prepare-env.sh dev
sh deploy/local/prepare-env.sh test
```

The helper writes `.env.dev` or `.env.test` with mode `0600`, plus a local TLS certificate and a password-protected Data Protection certificate under `deploy/local/secrets/`. Those paths are ignored by Git and Docker build contexts. The bootstrap administrator password is generated into the ignored environment file. The example files contain no usable credentials.

## Start and stop

Run from the repository root. The default profile starts only supporting infrastructure and provisions the private bucket. App services use `application`; the migration job runs before API/worker in that profile and is also available explicitly through `setup`. The bootstrap job remains in `setup` until T103 implements its command mode.

```sh
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml up -d
# Apply schema changes explicitly when the application profile is stopped:
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile setup run --rm migrate
# After T103 implements first-admin provisioning:
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile setup run --rm bootstrap-admin
# After both prerequisites have succeeded:
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile application up --build -d
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml down
```

Use `.env.test` in the same commands for the test environment. It has a different Compose project name, host ports, database volumes, private Storage bucket, and generated secrets. Compose scopes all named networks and volumes to the project name. The `down` command preserves volumes; `down -v` deletes the environment's databases, Storage files, and Data Protection key ring.

Open the PWAs at `https://dashboard.localhost:8443/` and `https://partner.localhost:8443/` for development, or port `9443` for test. Mailpit is at `http://127.0.0.1:8025` (test: `8125`). The generated local TLS certificate is self-signed; trust the matching `*-localhost.crt` in the local operating system/browser if you need a warning-free HTTPS session.

Both PWAs use the same-origin `/api` path, while their distinct host names retain separate browser origins. Nginx accepts only the two configured names, overwrites forwarded host/protocol/address headers, and sends `/api` to the API. The template is mounted at `/etc/nginx/templates/default.conf.template`; the Nginx entrypoint substitutes only the three `JUSTINA_*` deployment variables. Forwarded authorities include the external HTTPS port, so dev and test origins remain distinct. API replies and proxy errors under `/api` use `no-store`; API request/response buffering is disabled. The access-log format omits query strings and Referer headers.

The API accepts only the explicit proxy IP on a dedicated `proxy-api` network. Development uses `172.30.10.0/29` with proxy `172.30.10.2`; test uses `172.30.11.0/29` with proxy `172.30.11.2`. `PROXY_NETWORK_SUBNET` and `TRUSTED_PROXY_IP` can be changed together if these ranges conflict with existing networks. Add these nonsecret entries from the matching example when reusing an older generated environment file. The API is not connected to the PWA `edge` network, and no API port is published. Do not enable `ASPNETCORE_FORWARDEDHEADERS_ENABLED` or trust an entire private network.

`TrustedProxy:DashboardOrigin`, `TrustedProxy:PartnerOrigin` and `TrustedProxy:KnownProxies` are mandatory for the HTTP host; migration mode does not need them. The boundary accepts one forwarded hop, requires HTTPS, validates the original and forwarded authorities against configuration, and rejects a supplied browser Origin from another public/environment. `HttpContext.GetPublicRequestContext()` exposes the server-selected audience, origin and session-cookie name for T008/T098. A cookie or `X-Justina-Audience`/`X-Justina-Origin` input cannot select the audience. Session validation and CSRF remain separate gates. OpenAPI is available only in Development at `/api/openapi/v1.json` through the same boundary.

PostgreSQL and Mailpit ports bind to loopback only. The API and worker can reach the app database, Storage, Mailpit, and outbound network; the app database, Storage stack, Mailpit, and proxy-facing network are otherwise isolated. API and worker replicas alone mount the project's persistent Data Protection key volume and the certificate used to encrypt its contents.

## Components and provenance

The application build uses the pinned .NET SDK image `mcr.microsoft.com/dotnet/sdk:11.0.100-rc.2`, matching `global.json`. Runtime images are also fixed to .NET 11 RC2; nginx, PostgreSQL, Mailpit, and the Storage provisioning curl image use fixed tags.

The self-hosted Supabase subset follows the official [`self-hosted/v0.8.3` Docker Compose configuration](https://github.com/supabase/supabase/blob/self-hosted/v0.8.3/docker/docker-compose.yml): PostgreSQL, PostgREST, Storage API, and imgproxy. The image tags match that release's Compose file. The upstream database init scripts are kept under `supabase/volumes/db/` and mounted read-only at their upstream init paths. Supabase Auth, Studio, Realtime, Supavisor, Edge Runtime, and analytics are not started. In particular, application identities live in the separate Justina app database and use the host's ASP.NET Identity implementation.

`migrate` runs `dotnet Justina.Api.dll --migrate` in `setup` and `application`; it requires a database connection and exits after migration. `provision-storage` runs with the default infrastructure profile, creates the environment-specific private bucket, and treats an existing bucket as success. `bootstrap-admin` is also in the `setup` profile; T103 must implement its CLI mode before running it. Run it only after migration succeeds:

```sh
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile setup run --rm bootstrap-admin
```

The bootstrap credentials are development-only and read from the ignored environment file; do not copy them to another environment. Enable first-admin setup only after T103 is complete. Docker/Nginx runtime checks remain pending when the local Docker daemon is unavailable; Compose configuration validation alone does not exercise TLS or header forwarding.
