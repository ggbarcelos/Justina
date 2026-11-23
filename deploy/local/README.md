# Local Docker environments

This folder contains isolated development and test stacks. Generated credentials are local-only and must never be reused outside these environments.

## Prepare an environment

Create credentials once per environment. The helper refuses to overwrite an existing environment or its generated certificates.

```sh
sh deploy/local/prepare-env.sh dev
sh deploy/local/prepare-env.sh test
```

The helper writes `.env.dev` or `.env.test` with mode `0600`, plus a local TLS certificate and a password-protected Data Protection certificate under `deploy/local/secrets/`. Those paths are ignored by Git and Docker build contexts. The bootstrap administrator password is generated into the ignored environment file. The example files contain no usable credentials.

The host loads its identity defaults from the `IDENTITY_*` values in the environment file: sessions last 8 hours, internal password login locks after 5 failed attempts for 5 minutes, account invitations last 24 hours, and password reset tokens last 1 hour. These values can be adjusted per environment. The API and worker use the same persistent key-ring volume and certificate; cookie authentication schemes and identity-message envelopes use separate Data Protection purposes.

## Start and stop

Run from the repository root. The default profile starts supporting infrastructure and provisions the private bucket. App services use `application`; the migration and first-administrator bootstrap jobs use `setup`. The bootstrap command is implemented and can be run after migrations.

```sh
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml up -d
# Apply schema changes and provision the first administrator in a fresh environment:
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile setup run --rm --build migrate
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile setup run --rm --build bootstrap-admin
# After both prerequisites have succeeded:
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile application up --build -d
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml down
```

Use `.env.test` in the same commands for the test environment. It has a different Compose project name, host ports, database volumes, private Storage bucket, and generated secrets. Compose scopes all named networks and volumes to the project name. The `down` command preserves volumes; `down -v` deletes the environment's databases, Storage files, and Data Protection key ring.

Open the PWAs at `https://dashboard.localhost:8443/` and `https://partner.localhost:8443/` for development, or port `9443` for test. Mailpit is at `http://127.0.0.1:8025` (test: `8125`). The generated local TLS certificate is self-signed; trust the matching `*-localhost.crt` in the local operating system/browser if you need a warning-free HTTPS session.

Both PWAs use the same-origin `/api` path, while their distinct host names retain separate browser origins. Nginx accepts only the two configured names, overwrites forwarded host/protocol/address headers, and sends `/api` to the API. The template is mounted at `/etc/nginx/templates/default.conf.template`; the Nginx entrypoint substitutes only the three `JUSTINA_*` deployment variables. Forwarded authorities include the external HTTPS port, so dev and test origins remain distinct. API replies and proxy errors under `/api` use `no-store`; API request/response buffering is disabled. The access-log format omits query strings and Referer headers.

The API and proxy have fixed, distinct addresses on a dedicated `proxy-api` network; the API trusts only the proxy address. Development uses `172.30.10.0/29` with proxy `172.30.10.2` and API `172.30.10.3`; test uses `172.30.11.0/29` with proxy `172.30.11.2` and API `172.30.11.3`. `PROXY_NETWORK_SUBNET`, `TRUSTED_PROXY_IP`, and `API_PROXY_NETWORK_IP` can be changed together if these ranges conflict with existing networks. Add these nonsecret entries from the matching example when reusing an older generated environment file. The API is not connected to the PWA `edge` network, and no API port is published. Do not enable `ASPNETCORE_FORWARDEDHEADERS_ENABLED` or trust an entire private network.

`TrustedProxy:DashboardOrigin`, `TrustedProxy:PartnerOrigin` and `TrustedProxy:KnownProxies` are mandatory for the HTTP host; migration mode does not need them. The boundary accepts one forwarded hop, requires HTTPS, validates the original and forwarded authorities against configuration, and rejects a supplied browser Origin from another public/environment. `HttpContext.GetPublicRequestContext()` exposes the server-selected audience, origin and session-cookie name for T008/T098. A cookie or `X-Justina-Audience`/`X-Justina-Origin` input cannot select the audience. Session validation and CSRF remain separate gates. OpenAPI is available only in Development at `/api/openapi/v1.json` through the same boundary.

PostgreSQL and Mailpit ports bind to loopback only. The API and worker can reach the app database, Storage, Mailpit, and outbound network; the app database, Storage stack, Mailpit, and proxy-facing network are otherwise isolated. API and worker replicas alone mount the project's persistent Data Protection key volume and the certificate used to encrypt its contents.

## Test the first partner access flow

Use this sequence on the development stack before testing leads or other partner workflows:

1. Prepare `.env.dev` once with `sh deploy/local/prepare-env.sh dev` if it does not exist. The helper will not overwrite an existing environment or its generated secrets. To use Outlook.com delivery, complete the app registration and run `python3 deploy/local/authorize-outlook-smtp.py` now, before bootstrapping the administrator, so the activation email also reaches the Outlook inbox.
2. Start infrastructure with `docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml up -d`.
3. On a fresh database, apply migrations and create the initial administrator using the `setup` commands above. Skip bootstrap if this database already has its initial administrator. The job reads the address from `BOOTSTRAP_ADMIN_EMAIL` in the ignored environment file and queues an activation message; it does not print the activation token.
4. Start the application with `docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile application up --build -d`.
5. Open Mailpit at `http://127.0.0.1:8025` (or the configured sender's inbox when real SMTP is enabled), open the initial administrator activation message, follow its link, and set the administrator password. Sign in at `https://dashboard.localhost:8443/login` and open **Parceiros e acessos** (`/administration`). Trust the local development certificate in the browser if prompted.
6. Create a partner, set its maximum access scope, then add a contact with an email address you can identify in Mailpit or access directly. Select an access level and at least one effective permission; a contact without effective access cannot authenticate. The contact account is passwordless and does not receive a message until it requests a code.
7. Open `https://partner.localhost:8443/login`, enter that contact's email, and request a code. In Mailpit (or the contact's inbox when real SMTP is configured), open the Justina access message and follow its link. The link opens the code-entry step with the registered email filled in; enter the code from the message. The code is valid for ten minutes and is consumed on successful use.
8. Confirm that the contact reaches the partner area. Requesting another code replaces the previous one. Use the partner PWA origin for browser testing; the same origin serves the site and installable PWA.

Development email defaults to Mailpit and is not sent to external mailboxes. Outlook.com can be used as an SMTP transport only; this does not connect or access an Outlook calendar. It uses `smtp-mail.outlook.com`, port `587`, STARTTLS, and OAuth2 rather than a Microsoft account password or app password. Register an app in [Microsoft Entra](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app) that supports personal Microsoft accounts, configure it as a public client for [device-code sign-in](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-device-code), and grant delegated `SMTP.Send` as described in Microsoft's [SMTP OAuth guide](https://learn.microsoft.com/en-us/exchange/client-developer/legacy-protocols/how-to-authenticate-an-imap-pop-smtp-application-by-using-oauth). Then run `python3 deploy/local/authorize-outlook-smtp.py` and complete the Microsoft sign-in shown by the script. All Justina emails use `controladoria@advgoulart.com.br` as their sender; the authenticated SMTP account must be authorized by the provider to send from that address. The script stores the client ID and refresh token in the ignored `deploy/local/.env.dev` with restrictive file permissions, and sets the SMTP host, port, TLS, approved sender, and account name. Do not share the refresh token or commit `.env.dev`. Recreate the API and worker containers with `docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile application up --build -d api worker`. The address on the partner contact remains the recipient, so its code is delivered to that real mailbox. This switches all local identity mail (including activation and recovery links) to the configured SMTP server. The test environment stays pinned to Mailpit. To test with a different contact, add that contact through the administrator area and repeat from step 7. If the initial administrator activation expires before it is used, reissue it for the same bootstrap identity with `docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile setup run --rm --build bootstrap-admin --resend-bootstrap-admin`. Do not run bootstrap against a database that already has a different bootstrap identity.

The code for this flow is implemented. Its full browser acceptance cycle and real Mailpit delivery remain validation gates; this procedure makes the local manual flow available without claiming those gates have passed.

## Run the local test suites

Prepare `.env.test`, start Docker Engine, then run from the repository root:

```sh
bash deploy/local/test.sh
```

The runner uses the fixed `justina-test` Compose project. It builds and starts the API, worker, dashboard, partner PWA, and HTTPS proxy with a dedicated PostgreSQL database, local Supabase Storage, and Mailpit. It runs the unit, API integration, and reference-host xUnit projects, then the browser project against the published PWA containers through Playwright. The test project and its named volumes are removed on exit; development project volumes are outside this cleanup scope.

A failing test suite does not prevent the remaining xUnit projects or browser suite from running. The runner preserves the first failing exit code and still cleans up the test stack. Startup and published-asset failures stop execution because the remaining checks require those services. A cleanup failure produces a nonzero exit when the suites passed.

### Docker disk I/O errors

Check free space on the host as well as inside the VM when Docker reports an I/O error reading image blobs or writing `containerd/meta.db`. A sparse VM disk can have free space inside Linux while the macOS data volume is full. Reclaim reconstructible caches, stop active workloads, and restart Colima with `colima stop` followed by `colima start`; its existing disks and volumes are preserved. If the guest kernel recommends a filesystem check, stop Docker/containerd and unmount every bind mount of the data disk before checking it. Run that recovery only against the disk identified by `lsblk`, and restore its mounts before starting the services.

After recovery, verify image reads and a normal test run. `docker image prune` removes only dangling images; it can reclaim intermediate build images without deleting named images or volumes. `colima ssh -- sudo fstrim -av` returns unused disk blocks to the host. Check host free space again before rebuilding. The test runner does not perform global cache cleanup or VM resets automatically.

Graph sandbox and physical push profiles are opt-in:

```sh
bash deploy/local/test.sh --graph-sandbox
bash deploy/local/test.sh --physical-push
```

The normal xUnit run receives deterministic Graph and push mode settings. Each run prints the status of both external gates; a gate that was not requested is reported as `NOT RUN — UNVERIFIED`. Before an opt-in gate starts, the runner verifies that test source consumes its mode variable; otherwise it exits early and reports the gate as unverified. Neither external gate currently has a test consumer, so both remain unverified. Their Compose profiles use separate networks and explicitly enable outbound networking when a consumer is added.

## Components and provenance

The application build uses the pinned .NET 11 GA SDK image `mcr.microsoft.com/dotnet/sdk:11.0.100`, matching `global.json`. API and worker images use the pinned ASP.NET Core runtime `mcr.microsoft.com/dotnet/aspnet:11.0.0`; nginx, PostgreSQL, Mailpit, and the Storage provisioning curl image also use fixed tags.

The self-hosted Supabase subset follows the official [`self-hosted/v0.8.3` Docker Compose configuration](https://github.com/supabase/supabase/blob/self-hosted/v0.8.3/docker/docker-compose.yml): PostgreSQL, PostgREST, Storage API, and imgproxy. The image tags match that release's Compose file. The upstream database init scripts are kept under `supabase/volumes/db/` and mounted read-only at their upstream init paths. Supabase Auth, Studio, Realtime, Supavisor, Edge Runtime, and analytics are not started. In particular, application identities live in the separate Justina app database and use the host's ASP.NET Identity implementation.

`migrate` runs `dotnet Justina.Api.dll --migrate` in `setup` and `application`; it requires a database connection and exits after migration. `provision-storage` runs with the default infrastructure profile, creates the environment-specific private bucket, and treats an existing bucket as success. `bootstrap-admin` is in the `setup` profile and creates the first internal administrator only after migration succeeds:

```sh
docker compose --env-file deploy/local/.env.dev -f deploy/local/compose.yml --profile setup run --rm --build bootstrap-admin
```

The bootstrap settings are development-only and read from the ignored environment file; do not copy them to another environment. Docker/Nginx runtime checks still require an available local Docker daemon; Compose configuration validation alone does not exercise TLS or header forwarding.
