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
# GODOT_BIN (or godot on PATH) with its Web templates adds a real Godot export (godot-export.sh,
# specs/stack/publish-godot.spec.ts); E2E_GAME_ZIPS=a.zip:b.zip runs other games' ZIPs through it too.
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
        -h|--help) sed -n '3,19p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
        *) echo "Unknown option: $1 (see --help)" >&2; exit 2 ;;
    esac
done

for tool in docker node npm python3; do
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
python3 "$ROOT/examples/web-game/package.py" >/dev/null || exit 1
# The native project test needs the editor's own ZIP and the draft it was built from.
node "$ROOT/test/creation/kits/build.mjs" "$E2E/.build/kit.zip" || exit 1
# The Godot scenarios (specs/stack/publish-godot.spec.ts) play a fresh Web export of examples/cloud-save-demo. With Godot
# installed they must pass; without it they skip, unless E2E_GODOT=require. E2E_GODOT=skip leaves them out.
export E2E_GODOT="${E2E_GODOT:-auto}"
if [[ "$E2E_GODOT" != "skip" ]]; then
    godot_status=0
    "$E2E/godot-export.sh" || godot_status=$?
    if [[ $godot_status -eq 0 ]]; then
        E2E_GODOT=require
    elif [[ $godot_status -ne 3 || "$E2E_GODOT" == "require" ]]; then
        exit 1
    else
        echo "Godot is not installed: the Godot scenarios will be skipped (see test/e2e/README.md)"
        rm -f "$E2E/.build/cloud-save-demo.zip"
    fi
else
    rm -f "$E2E/.build/cloud-save-demo.zip"
fi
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
