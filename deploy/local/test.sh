#!/usr/bin/env bash
set -Eeuo pipefail

script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
compose_file="$script_dir/compose.yml"
env_file="$script_dir/.env.test"
test_project=justina-test
run_graph_sandbox=false
run_physical_push=false

usage() {
    cat <<'EOF'
Usage: ./deploy/local/test.sh [--graph-sandbox] [--physical-push]

Runs the deterministic test suites in the isolated justina-test Compose project.
The optional Graph and physical push gates run only when their explicit flags are supplied.
EOF
}

while (($#)); do
    case "$1" in
        --graph-sandbox)
            run_graph_sandbox=true
            ;;
        --physical-push)
            run_physical_push=true
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "Unknown option: $1" >&2
            usage >&2
            exit 2
            ;;
    esac
    shift
done

graph_gate_status="NOT RUN — UNVERIFIED"
physical_push_gate_status="NOT RUN — UNVERIFIED"
report_gate_status() {
    printf 'Graph sandbox gate: %s\n' "$graph_gate_status"
    printf 'Physical push gate: %s\n' "$physical_push_gate_status"
}
trap report_gate_status EXIT

if [[ ! -f "$env_file" || -L "$env_file" ]]; then
    echo "Missing deploy/local/.env.test. Run 'sh deploy/local/prepare-env.sh test' first." >&2
    exit 2
fi

read_env_value() {
    local requested_key=$1
    awk -F= -v key="$requested_key" '
        $1 == key {
            count++
            value = substr($0, index($0, "=") + 1)
        }
        END {
            if (count != 1) {
                exit 1
            }
            print value
        }
    ' "$env_file"
}

require_env_value() {
    local key=$1
    local expected=$2
    local actual
    if ! actual=$(read_env_value "$key"); then
        echo "deploy/local/.env.test must define $key exactly once." >&2
        exit 2
    fi
    if [[ "$actual" != "$expected" ]]; then
        echo "deploy/local/.env.test must set $key=$expected; refusing to touch another environment." >&2
        exit 2
    fi
}

require_env_value COMPOSE_PROJECT_NAME justina-test
require_env_value STACK_ENV test
require_env_value PRIVATE_STORAGE_BUCKET justina-documents-test
require_env_value STORAGE_FILE_NAMESPACE justina-test-files
proxy_port=$(read_env_value PROXY_HTTPS_PORT) || {
    echo "deploy/local/.env.test must define PROXY_HTTPS_PORT exactly once." >&2
    exit 2
}
if [[ ! "$proxy_port" =~ ^[0-9]+$ ]]; then
    echo "PROXY_HTTPS_PORT in deploy/local/.env.test must be numeric." >&2
    exit 2
fi

test_source_has_mode_consumer() {
    local mode=$1
    local source_file
    while IFS= read -r -d '' source_file; do
        if grep -Fq -- "$mode" "$source_file"; then
            return 0
        fi
    done < <(find "$script_dir/../../tests" -type f -name '*.cs' ! -path '*/bin/*' ! -path '*/obj/*' -print0)
    return 1
}

if [[ "$run_graph_sandbox" == true ]] && ! test_source_has_mode_consumer JUSTINA_TEST_GRAPH_MODE; then
    graph_gate_status="NOT RUN — UNVERIFIED (no test consumer)"
    echo "Graph sandbox gate is unverified: no C# test source consumes JUSTINA_TEST_GRAPH_MODE." >&2
    exit 2
fi
if [[ "$run_physical_push" == true ]] && ! test_source_has_mode_consumer JUSTINA_TEST_PUSH_MODE; then
    physical_push_gate_status="NOT RUN — UNVERIFIED (no test consumer)"
    echo "Physical push gate is unverified: no C# test source consumes JUSTINA_TEST_PUSH_MODE." >&2
    exit 2
fi

if ! command -v docker >/dev/null 2>&1; then
    echo "Docker CLI is required to run the local test stack." >&2
    exit 127
fi
if ! command -v curl >/dev/null 2>&1; then
    echo "curl is required to wait for the published PWA assets." >&2
    exit 127
fi
if ! docker compose version >/dev/null 2>&1; then
    echo "Docker Compose is required to run the local test stack." >&2
    exit 127
fi

compose() {
    local -a unset_args=(-u COMPOSE_PROJECT_NAME -u COMPOSE_FILE -u COMPOSE_PROFILES -u COMPOSE_ENV_FILES -u JUSTINA_TEST_GRAPH_MODE -u JUSTINA_TEST_PUSH_MODE)
    local line key
    while IFS= read -r line || [[ -n "$line" ]]; do
        [[ "$line" =~ ^[[:space:]]*(#|$) || "$line" != *=* ]] && continue
        key=${line%%=*}
        if [[ "$key" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]]; then
            unset_args+=(-u "$key")
        fi
    done < "$env_file"

    env "${unset_args[@]}" \
        TEST_DASHBOARD_HOST=dashboard.justina.test \
        TEST_PARTNER_HOST=partner.justina.test \
        docker compose \
        --project-name "$test_project" \
        --env-file "$env_file" \
        --file "$compose_file" \
        "$@"
}

compose config --quiet
if ! docker info >/dev/null 2>&1; then
    echo "Docker Engine is unavailable; the isolated test stack was not started." >&2
    exit 1
fi

cleanup_needed=false
cleanup() {
    local test_status=$?
    local cleanup_status=0
    trap - EXIT INT TERM

    if [[ "$cleanup_needed" == true ]]; then
        if compose \
            --profile setup \
            --profile application \
            --profile test-runner \
            --profile graph-sandbox \
            --profile physical-push \
            down --volumes --remove-orphans; then
            :
        else
            cleanup_status=$?
            echo "Failed to clean the justina-test Compose project." >&2
        fi
    fi

    if ((test_status == 0 && cleanup_status != 0)); then
        test_status=$cleanup_status
    fi
    report_gate_status
    exit "$test_status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

cleanup_needed=true
if compose --profile application --profile test-runner up --build --detach --wait \
    api dashboard partner proxy playwright; then
    :
else
    startup_status=$?
    echo "The isolated test stack failed to start; collecting migration and database logs." >&2
    compose --profile application --profile test-runner logs --no-color --timestamps --tail=200 migrate app-db || true
    exit "$startup_status"
fi

wait_for_published_services() {
    local attempt
    for ((attempt = 1; attempt <= 60; attempt++)); do
        if curl --silent --fail --insecure \
            --resolve "dashboard.justina.test:${proxy_port}:127.0.0.1" \
            "https://dashboard.justina.test:${proxy_port}/manifest.webmanifest" >/dev/null \
            && curl --silent --fail --insecure \
                --resolve "partner.justina.test:${proxy_port}:127.0.0.1" \
                "https://partner.justina.test:${proxy_port}/manifest.webmanifest" >/dev/null \
            && curl --silent --fail --insecure --max-time 5 \
                --resolve "dashboard.justina.test:${proxy_port}:127.0.0.1" \
                "https://dashboard.justina.test:${proxy_port}/api/v1/auth/csrf" >/dev/null \
            && curl --silent --fail --insecure --max-time 5 \
                --resolve "partner.justina.test:${proxy_port}:127.0.0.1" \
                "https://partner.justina.test:${proxy_port}/api/v1/auth/csrf" >/dev/null; then
            return 0
        fi
        sleep 1
    done

    echo "The test proxy could not serve both PWA manifests and the CSRF endpoint." >&2
    return 1
}

wait_for_published_services
test_status=0
run_test_group() {
    if compose --profile application --profile test-runner run --no-deps --build --rm "$1"; then
        return 0
    else
        group_status=$?
        if ((test_status == 0)); then
            test_status=$group_status
        fi
    fi
    return 0
}

run_test_group tests
# Integration tests run their own processors against this database. Start the
# standalone worker only after they finish so it cannot claim their queued jobs.
compose --profile application --profile test-runner up --build --detach --wait worker
run_test_group browser-tests

if [[ "$run_graph_sandbox" == true ]]; then
    graph_gate_status="RUNNING"
    if compose --profile application --profile graph-sandbox run --build --rm tests-graph-sandbox; then
        graph_gate_status="EXECUTED (exit 0)"
    else
        gate_status=$?
        graph_gate_status="FAILED (exit $gate_status)"
        exit "$gate_status"
    fi
fi

if [[ "$run_physical_push" == true ]]; then
    physical_push_gate_status="RUNNING"
    if compose --profile application --profile physical-push run --build --rm tests-physical-push; then
        physical_push_gate_status="EXECUTED (exit 0)"
    else
        gate_status=$?
        physical_push_gate_status="FAILED (exit $gate_status)"
        exit "$gate_status"
    fi
fi

exit "$test_status"
