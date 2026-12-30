#!/usr/bin/env bash
# Validate pins and exercise detached signing using a disposable key.
set -euo pipefail
cd "$(dirname "$0")/../.."
for project in examples/artifacts/*/; do
  python3 -I tools/artifacts/artifact.py check "$project"
done
cd spa/ayrport
output=$(mktemp -d)
trap 'rm -rf "$output"' EXIT
openssl genpkey -algorithm Ed25519 -out "$output/offline.pem"
export AYRPORT_CATALOG_PUBLIC_KEY="$output/pub.pem"
export AYRPORT_CATALOG_SIGNATURE="$output/catalog.sig"
openssl pkey -in "$output/offline.pem" -pubout -out "$AYRPORT_CATALOG_PUBLIC_KEY"
openssl pkeyutl -sign -rawin -inkey "$output/offline.pem" \
  -in src/app/features/artifact/catalog.lock.ts -out "$AYRPORT_CATALOG_SIGNATURE"
node scripts/starter.mjs
printf x >>"$AYRPORT_CATALOG_SIGNATURE"
if node scripts/starter.mjs >/dev/null 2>&1; then
  echo "Invalid signature was accepted" >&2
  exit 1
fi
