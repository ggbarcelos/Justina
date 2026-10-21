# Trusted HTTPS proxy

`proxy.conf` is an Nginx entrypoint template for the remote Compose deployment added in T093. Mount it read-only at `/etc/nginx/templates/default.conf.template`; mount the certificate and private key at `/etc/nginx/tls/tls.crt` and `/etc/nginx/tls/tls.key`. The certificate must cover both approved host names. Only port 443 is served, and unknown hosts are rejected.

Supply these deployment values explicitly, with real approved DNS names and the externally visible HTTPS port:

| Proxy variable | API setting |
| --- | --- |
| `JUSTINA_DASHBOARD_HOST` | Host in `TrustedProxy__DashboardOrigin=https://<dashboard-host>:<public-port>` |
| `JUSTINA_PARTNER_HOST` | Host in `TrustedProxy__PartnerOrigin=https://<partner-host>:<public-port>` |
| `JUSTINA_PUBLIC_HTTPS_PORT` (normally `443`) | The same port in both approved origins |
| Proxy's fixed address on its dedicated API network | `TrustedProxy__KnownProxies__0=<exact-proxy-IP>`; add explicit indices only for additional approved proxies |

Set `NGINX_ENVSUBST_FILTER` to `^(JUSTINA_DASHBOARD_HOST|JUSTINA_PARTNER_HOST|JUSTINA_PUBLIC_HTTPS_PORT)$`. In Compose YAML, escape the final dollar sign as `$$`. This preserves Nginx request variables such as `$remote_addr`. The two host names must differ because cookies are not isolated by port. The API rejects missing/invalid origin or proxy settings at startup, and migration mode does not require them.

Use an internal network shared only by API replicas and the proxy, assign the proxy a fixed IP, and keep the API's port unpublished. The proxy and static PWA hosts use a different edge network. Configure the exact proxy IP in the API; never trust a whole RFC1918 range or enable `ASPNETCORE_FORWARDEDHEADERS_ENABLED`. The API verifies the immediate peer before applying one symmetric set of forwarded headers. IPv4-mapped IPv6 addresses represent the same explicitly configured peer.

The proxy replaces Host, forwarded host/protocol/client-IP and X-Real-IP; removes Forwarded, forwarded prefix/port, original forwarding metadata and client-supplied audience/origin hints; and preserves the browser's Origin for the API to validate. The public audience comes only from the configured HTTPS authority. T008/T098 must select authentication via `HttpContext.GetPublicRequestContext()`, then validate the matching session and apply CSRF/authorization. A partner cookie presented to the dashboard cannot change its public context.

API paths keep `/api` unchanged. Responses, including proxy failures, use `no-store`, and request/response buffering is disabled for byte streaming. The access log omits query strings and Referer to avoid logging activation/reset query tokens. OpenAPI remains Development-only under `/api/openapi/v1.json`.

Before enabling traffic, render the template in the pinned Nginx image, run `nginx -t`, then exercise both HTTPS hosts through the real proxy. Verify rejected unknown hosts, forged forwarding headers, cross-public Origin and direct API access, and verify the correct selected audience and cookie scheme in the identity pipeline. These runtime checks require Docker and are not replaced by `docker compose config`. Production domains, certificates, remote network addresses and T093 Compose wiring remain deployment inputs.

The ASP.NET Core behavior follows [Microsoft's forwarded-header configuration](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-11.0).
