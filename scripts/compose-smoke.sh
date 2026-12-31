#!/usr/bin/env bash
# Smoke test of a running compose stack: health, /api/config, the web app's index, a large bearer token through nginx and
# Kestrel, and the game domain, where the app and its API don't exist. Needs curl and jq. CI runs it (cloudbuild/ci.yaml)
# against the stack it starts; signing in, publishing and playing are in test/e2e.
#
#   docker compose -f compose.yaml -f test/e2e/compose.e2e.yaml up --build --wait
#   scripts/compose-smoke.sh [http://app.ayrport.localhost:8080]
set -euo pipefail

base=${1:-http://app.ayrport.localhost:8080}
port=${base##*:}
works=${WORK_ROOT_DOMAIN:-games.example.localhost}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# *.localhost names are this machine, as browsers resolve them.
request() { curl -sS --connect-to '::127.0.0.1:' "$@"; }

expect_status() {
  local what=$1 expected=$2 status
  shift 2
  status=$(request -o /dev/null -w '%{http_code}' "$@")
  if [[ $status != "$expected" ]]; then
    echo "FAIL  $what: expected $expected, got $status" >&2
    exit 1
  fi
  echo "ok    $what"
}

expect_status "the API's own checks aren't public" 404 "$base/health/ready"

request -f "$base/api/config" >"$work/config.json"
if ! jq -e '(.signIn.authority | length > 0) and .signIn.clientId == "ayrport"
    and .settings.catalog.publishable' "$work/config.json" >/dev/null; then
  echo "FAIL  /api/config: no sign-in through Accounts, or no publishing" >&2
  jq . "$work/config.json" >&2
  exit 1
fi
echo "ok    /api/config"

request -f "$base/" >"$work/index.html"
grep -q '<app-root' "$work/index.html"
echo "ok    the web app's index"

request -f "$base/3rdpartylicenses.txt" >"$work/licenses.txt"
grep -q '^License: ' "$work/licenses.txt" || { echo "FAIL  /3rdpartylicenses.txt has no licenses" >&2; exit 1; }
echo "ok    the licenses of the web app's npm dependencies"

# The large header must reach authentication (401), not be rejected by the proxy (400/431).
expect_status "a 15 KB invalid bearer token is refused by authentication" 401 \
  -H "Authorization: Bearer $(head -c 15000 /dev/zero | tr '\0' 'a')" "$base/api/workspaces"

# None of the hosts of works may fall back to the web app or serve its API.
for host in "g-l$(printf '%032d' 0)" start shared; do
  for path in api/config health/ready _shared/missing.wasm; do
    expect_status "$host.$works has no /$path" 404 "http://$host.$works:$port/$path"
  done
done
