#!/usr/bin/env bash
#
# Ayrport end-to-end tests (test/e2e/README.md): starts the compose stack (compose.yaml with compose.e2e.yaml, which
# adds a stand-in for Accounts), waits for it to be healthy, runs the Playwright specs against it and stops everything
# again, volumes included.
#
# Usage, from anywhere:
#   test/e2e/run.sh                       every spec
#   test/e2e/run.sh --keep                leave the stack running afterwards (stop it with --down)
#   test/e2e/run.sh --down                stop a kept stack and remove its volumes
#   test/e2e/run.sh -- -g "replacement"   arguments after -- go to Playwright
#
# E2E_FILES=<folder> takes each .ayr file in it from the upload to a player and back to a file (specs/stack/files.spec.ts).
# E2E_BROWSERS=firefox runs every spec in Firefox as well as Chromium.
#
# Exit codes: 0 when every spec passed, 1 otherwise, 2 for a usage error.

set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
E2E="$ROOT/test/e2e"

export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-ayrport-e2e}"
export HTTP_PORT="${HTTP_PORT:-18061}"
export POSTGRES_PORT="${POSTGRES_PORT:-18062}"
export ACCOUNTS_PORT="${ACCOUNTS_PORT:-18063}"
export E2E_RUN="${E2E_RUN:-$(date +%s | tail -c 6)}"
export COMPOSE_FILE=compose.yaml:test/e2e/compose.e2e.yaml

keep=false
playwright_args=()
while [[ $# -gt 0 ]]; do
    case "$1" in
        --keep) keep=true; shift ;;
        --down)
            cd "$ROOT" && docker compose down -v --remove-orphans
            exit $?
            ;;
        --) shift; playwright_args=("$@"); break ;;
        -h|--help) sed -n '3,18p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
        *) echo "Unknown option: $1 (see --help)" >&2; exit 2 ;;
    esac
done

for tool in docker node npm; do
    command -v "$tool" >/dev/null 2>&1 || { echo "$tool not found" >&2; exit 2; }
done
docker compose version >/dev/null 2>&1 || { echo "docker compose (v2) not found" >&2; exit 2; }

compose() { (cd "$ROOT" && docker compose "$@"); }

stop_stack() {
    if [[ "$keep" == "true" ]]; then
        echo "The stack is still running (project $COMPOSE_PROJECT_NAME); stop it with: test/e2e/run.sh --down"
    else
        echo "Stopping the stack and removing its volumes"
        compose down -v --remove-orphans >/dev/null 2>&1 || true
    fi
}

echo "Installing the test tools"
browsers=(chromium)
if [[ ",${E2E_BROWSERS:-}," == *",firefox,"* ]]; then browsers+=(firefox); fi
# The stand-in for Accounts comes with the web app's packages.
[[ -d "$ROOT/spa/ayrport/node_modules/@jagveerllc/platform/test-accounts" ]] ||
    (cd "$ROOT/spa/ayrport" && npm ci --no-audit --no-fund) || exit 1
(cd "$E2E" && { [[ -d node_modules ]] || npm ci --no-audit --no-fund; } && npx playwright install "${browsers[@]}") || exit 1
# Sessions saved by an earlier run belong to that run's Accounts.
rm -rf "$E2E/test-results/.state"

trap stop_stack EXIT
trap 'exit 130' INT TERM

if ! compose up -d --build --wait --wait-timeout 600 --remove-orphans; then
    compose logs --no-color --tail 200 backend || true
    echo "The stack did not start" >&2
    exit 1
fi
if ! (cd "$E2E" && npx playwright test ${playwright_args[@]+"${playwright_args[@]}"}); then
    mkdir -p "$E2E/test-results" && compose logs --no-color --tail 300 backend > "$E2E/test-results/backend.log" 2>&1
    exit 1
fi
