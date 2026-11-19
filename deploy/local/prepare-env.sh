#!/bin/sh
set -eu

script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
stack=${1:-}

case "$stack" in
    dev)
        template="$script_dir/.env.example"
        output="$script_dir/.env.dev"
        tls_cert="$script_dir/secrets/dev-localhost.crt"
        tls_key="$script_dir/secrets/dev-localhost.key"
        dp_cert="$script_dir/secrets/dev-dataprotection.pfx"
        dp_key="$script_dir/secrets/dev-dataprotection.key"
        dp_crt="$script_dir/secrets/dev-dataprotection.crt"
        ;;
    test)
        template="$script_dir/.env.test.example"
        output="$script_dir/.env.test"
        tls_cert="$script_dir/secrets/test-localhost.crt"
        tls_key="$script_dir/secrets/test-localhost.key"
        dp_cert="$script_dir/secrets/test-dataprotection.pfx"
        dp_key="$script_dir/secrets/test-dataprotection.key"
        dp_crt="$script_dir/secrets/test-dataprotection.crt"
        ;;
    *)
        echo "Usage: sh deploy/local/prepare-env.sh {dev|test}" >&2
        exit 2
        ;;
esac

if [ -e "$output" ] || [ -e "$tls_cert" ] || [ -e "$tls_key" ] || [ -e "$dp_cert" ]; then
    echo "Local $stack environment already exists; refusing to overwrite credentials." >&2
    exit 1
fi

command -v openssl >/dev/null 2>&1 || { echo "openssl is required." >&2; exit 1; }
command -v python3 >/dev/null 2>&1 || { echo "python3 is required." >&2; exit 1; }

umask 077
mkdir -p "$script_dir/secrets"
chmod 700 "$script_dir/secrets"
complete=no
cleanup() {
    if [ "$complete" != yes ]; then
        rm -f "$output" "$tls_cert" "$tls_key" "$dp_cert" "$dp_key" "$dp_crt"
    fi
}
trap cleanup EXIT HUP INT TERM

export APP_DB_PASSWORD STORAGE_DB_PASSWORD STORAGE_JWT_SECRET DATA_PROTECTION_CERT_PASSWORD BOOTSTRAP_ADMIN_PASSWORD IDENTITY_PARTNER_ACCESS_CODE_HMAC_KEY
APP_DB_PASSWORD=$(openssl rand -hex 32)
STORAGE_DB_PASSWORD=$(openssl rand -hex 32)
STORAGE_JWT_SECRET=$(openssl rand -hex 32)
DATA_PROTECTION_CERT_PASSWORD=$(openssl rand -hex 32)
BOOTSTRAP_ADMIN_PASSWORD=$(openssl rand -hex 24)
IDENTITY_PARTNER_ACCESS_CODE_HMAC_KEY=$(openssl rand -base64 32)

python3 - "$template" "$output" <<'PY'
import base64
import hashlib
import hmac
import json
import os
import pathlib
import sys
import time

template = pathlib.Path(sys.argv[1])
output = pathlib.Path(sys.argv[2])
secret = os.environ["STORAGE_JWT_SECRET"].encode()

def b64url(value: bytes) -> str:
    return base64.urlsafe_b64encode(value).decode().rstrip("=")

def token(role: str) -> str:
    header = b64url(json.dumps({"alg": "HS256", "typ": "JWT"}, separators=(",", ":")).encode())
    payload = b64url(json.dumps({
        "iss": "supabase-local",
        "iat": int(time.time()),
        "exp": 4102444800,
        "role": role,
    }, separators=(",", ":")).encode())
    signing_input = f"{header}.{payload}".encode()
    signature = hmac.new(secret, signing_input, hashlib.sha256).digest()
    return f"{header}.{payload}.{b64url(signature)}"

values = {
    "APP_DB_PASSWORD": os.environ["APP_DB_PASSWORD"],
    "STORAGE_DB_PASSWORD": os.environ["STORAGE_DB_PASSWORD"],
    "STORAGE_JWT_SECRET": os.environ["STORAGE_JWT_SECRET"],
    "STORAGE_ANON_KEY": token("anon"),
    "STORAGE_SERVICE_KEY": token("service_role"),
    "DATA_PROTECTION_CERT_PASSWORD": os.environ["DATA_PROTECTION_CERT_PASSWORD"],
    "BOOTSTRAP_ADMIN_PASSWORD": os.environ["BOOTSTRAP_ADMIN_PASSWORD"],
    "IDENTITY_PARTNER_ACCESS_CODE_HMAC_KEY": os.environ["IDENTITY_PARTNER_ACCESS_CODE_HMAC_KEY"],
}

lines = []
seen = set()
for line in template.read_text().splitlines():
    if "=" in line and not line.lstrip().startswith("#"):
        key, value = line.split("=", 1)
        if value == "__GENERATE__":
            if key not in values:
                raise SystemExit(f"No generator is defined for {key}.")
            line = f"{key}={values[key]}"
            seen.add(key)
    lines.append(line)

missing = set(values) - seen
if missing:
    raise SystemExit("Template is missing generated settings: " + ", ".join(sorted(missing)))
output.write_text("\n".join(lines) + "\n")
output.chmod(0o600)
PY

openssl req -x509 -nodes -days 825 -newkey rsa:2048 \
    -keyout "$tls_key" -out "$tls_cert" \
    -subj "/CN=Justina $stack localhost" \
    -addext "subjectAltName=DNS:dashboard.localhost,DNS:partner.localhost,DNS:localhost,IP:127.0.0.1"
openssl req -x509 -nodes -days 3650 -newkey rsa:2048 \
    -keyout "$dp_key" -out "$dp_crt" \
    -subj "/CN=Justina $stack Data Protection"
openssl pkcs12 -export -out "$dp_cert" -inkey "$dp_key" -in "$dp_crt" \
    -passout env:DATA_PROTECTION_CERT_PASSWORD
rm -f "$dp_key" "$dp_crt"
chmod 600 "$tls_key" "$dp_cert"
if [ "${1:-dev}" = test ]; then
    # Compose bind-mounts this disposable PFX into non-root containers. Its host directory is 0700.
    chmod 444 "$dp_cert"
fi

complete=yes
echo "Created ignored development-only environment: $output"
echo "Generated local TLS and Data Protection credentials under $script_dir/secrets/"
