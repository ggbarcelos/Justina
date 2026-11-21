#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

root=/opt/justina
release_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
release_id=${release_dir##*/}
mode=${1:-}

if [[ "$release_dir" != "$root/releases/$release_id" || ! "$release_id" =~ ^[0-9]+-[0-9]+$ ]]; then
    echo "Run deploy.sh from /opt/justina/releases/<run-id>-<attempt>." >&2
    exit 2
fi

export JUSTINA_APP_ENVIRONMENT=Production JUSTINA_AUTH_REALM=off JUSTINA_AUTH_FILE=
project=justina-production
settings_file=$root/production.env
current=$root/current

case "$mode" in
    private-test)
        : "${2:?Registry actor required}"
        project=justina-private-test
        settings_file=$root/private-test.env
        current=$root/current-private-test
        export JUSTINA_APP_ENVIRONMENT=Testing JUSTINA_AUTH_REALM=off JUSTINA_AUTH_FILE=
        ;;
    deploy)
        : "${2:?Registry actor required}"
        ;;
    rollback)
        ;;
    *)
        echo "Usage: deploy.sh {deploy|private-test} <registry-actor> | rollback" >&2
        exit 2
        ;;
esac

exec 9>"$root/deploy.lock"
flock -x 9

compose=(docker compose --project-name "$project" --env-file "$settings_file" --env-file "$release_dir/images.env" -f "$release_dir/compose.yml")
running_services=(api worker dashboard partner proxy)

settings=$("${compose[@]}" config --format json | jq -ce '
    .services.proxy as $proxy |
    {
        hosts: [$proxy.environment.JUSTINA_DASHBOARD_HOST, $proxy.environment.JUSTINA_PARTNER_HOST],
        files: ([$proxy.volumes[].source] + [.secrets["data-protection"].file])
    }')
hosts=$(jq -er '
    .hosts | select(.[0] != .[1]) |
    select(all(.[]; test("^([a-z0-9]([a-z0-9-]*[a-z0-9])?\\.)+[a-z0-9]+$"))) | .[]
' <<<"$settings")

while IFS= read -r file; do
    if [[ ! -s "$file" ]]; then
        echo "Missing or empty deployment file: $file" >&2
        exit 2
    fi
done < <(jq -r '.files[]' <<<"$settings")

if [[ "$mode" != rollback ]]; then
    docker_config=$(mktemp -d)
    trap 'rm -rf -- "$docker_config"' EXIT
    export DOCKER_CONFIG="$docker_config"
    docker login ghcr.io --username "$2" --password-stdin
    "${compose[@]}" pull "${running_services[@]}" provision-storage
    "${compose[@]}" run --rm --no-deps --pull never -T provision-storage <"$release_dir/provision-storage.sh"

    # Quiesce the existing writers before a schema change.
    "${compose[@]}" stop worker api
    "${compose[@]}" run --rm --no-deps --pull never -T migrate </dev/null
fi

# Register the application containers in Docker DNS before starting nginx.
# Otherwise nginx may cache an initial DNS failure while they are recreated.
"${compose[@]}" up -d --pull never --force-recreate --wait --wait-timeout 90 api worker dashboard partner
"${compose[@]}" up -d --no-deps --pull never --force-recreate --wait --wait-timeout 90 proxy

probe_origin() {
    local host=$1 port=$2
    local curl_args=(--fail --silent --show-error --max-time 5 --noproxy '*' --resolve "$host:$port:127.0.0.1")
    curl "${curl_args[@]}" --output /dev/null "https://$host:$port/service-worker.js" &&
        curl "${curl_args[@]}" "https://$host:$port/api/v1/auth/csrf" |
        jq -e '.token | strings | length > 0' >/dev/null
}

ports=(8443 9444)
portal_index=0
while IFS= read -r host; do
    ready=false
    for attempt in {1..45}; do
        if probe_origin "$host" "${ports[$portal_index]}"; then
            ready=true
            break
        fi
        sleep 2
    done
    if [[ "$ready" != true ]]; then
        echo "HTTPS, PWA or API check failed for $host." >&2
        exit 1
    fi
    portal_index=$((portal_index + 1))
done <<<"$hosts"

worker=$("${compose[@]}" ps -q worker)
if [[ -z "$worker" || "$(docker inspect --format '{{.State.Running}} {{.RestartCount}}' "$worker")" != "true 0" ]]; then
    echo "The worker is not running stably." >&2
    exit 1
fi

if [[ "$mode" == private-test ]]; then
    "${compose[@]}" run --rm --no-deps --pull never -T bootstrap-admin </dev/null
fi

ln -sfn "$release_dir" "$current"
printf 'Release %s active.\n' "$release_id"
