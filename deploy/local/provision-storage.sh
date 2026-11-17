#!/bin/sh
set -eu

: "${STORAGE_SERVICE_KEY:?STORAGE_SERVICE_KEY is required}"
: "${PRIVATE_STORAGE_BUCKET:?PRIVATE_STORAGE_BUCKET is required}"

storage_base_url="${STORAGE_BASE_URL:-http://storage:5000}"
storage_base_url="${storage_base_url%/}"

case "$PRIVATE_STORAGE_BUCKET" in
  ''|*[!a-z0-9-]*)
    echo "PRIVATE_STORAGE_BUCKET must contain only lowercase letters, digits, and hyphens." >&2
    exit 2
    ;;
esac

status="$(curl --silent --show-error --connect-timeout 10 --max-time 30 --output /dev/null --write-out '%{http_code}' \
  --request POST "${storage_base_url}/bucket" \
  --header "apikey: ${STORAGE_SERVICE_KEY}" \
  --header "Authorization: Bearer ${STORAGE_SERVICE_KEY}" \
  --header 'Content-Type: application/json' \
  --data '{"id":"'"${PRIVATE_STORAGE_BUCKET}"'","name":"'"${PRIVATE_STORAGE_BUCKET}"'","public":false}')"

case "$status" in
  200|201)
    echo "Private Storage bucket ${PRIVATE_STORAGE_BUCKET} is provisioned."
    ;;
  # Storage versions may report an existing bucket as HTTP 400 or 409.
  # Neither response is accepted without verifying the existing private bucket.
  400|409)
    details="$(curl --silent --show-error --fail --connect-timeout 10 --max-time 30 \
      --header "apikey: ${STORAGE_SERVICE_KEY}" \
      --header "Authorization: Bearer ${STORAGE_SERVICE_KEY}" \
      "${storage_base_url}/bucket/${PRIVATE_STORAGE_BUCKET}")" || {
      echo "Storage bucket ${PRIVATE_STORAGE_BUCKET} already exists but could not be verified." >&2
      exit 1
    }

    if printf '%s' "$details" | grep -Eq '"public"[[:space:]]*:[[:space:]]*false'; then
      echo "Private Storage bucket ${PRIVATE_STORAGE_BUCKET} is already provisioned."
    else
      echo "Storage bucket ${PRIVATE_STORAGE_BUCKET} exists but is not private; refusing to continue." >&2
      exit 1
    fi
    ;;
  *)
    echo "Storage bucket provisioning failed with HTTP ${status}." >&2
    exit 1
    ;;
esac
