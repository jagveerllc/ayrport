#!/usr/bin/env bash
#
# Ayrport Test Runner
#
# Runs the backend (.NET), frontend (Angular) and SDK (Node and Python) tests, the end-to-end suite's lint and typecheck, and the
# packaging checks: the Helm chart (lint for every ci/ values file and the template assertions) and the compose files.
# The end-to-end scenarios themselves need the full stack: test/e2e/run.sh.
#
# Set AYRPORT_TEST_POSTGRES to a PostgreSQL connection string to run the database-backed backend tests too;
# without it they are skipped (see docs/testing.md). The user must be able to create databases.
#
# Usage:
#   ./test.sh          Run all tests
#   ./test.sh -v       Run with verbose output
#   ./test.sh -q       Run with minimal output (quiet mode)
#
# Exit codes:
#   0 - All tests passed
#   1 - One or more test suites failed

set -euo pipefail

# Colors for output
RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[0;33m'
BLUE='\033[0;34m'
NC='\033[0m' # No Color

# Script directory (repo root)
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# Options
VERBOSE=false
QUIET=false

# Parse arguments
while [[ $# -gt 0 ]]; do
    case $1 in
        -v|--verbose)
            VERBOSE=true
            shift
            ;;
        -q|--quiet)
            QUIET=true
            shift
            ;;
        -h|--help)
            echo "Ayrport Test Runner"
            echo ""
            echo "Usage: $0 [OPTIONS]"
            echo ""
            echo "Options:"
            echo "  -v, --verbose    Show full test output"
            echo "  -q, --quiet      Minimal output (only pass/fail per suite)"
            echo "  -h, --help       Show this help message"
            echo ""
            echo "Set AYRPORT_TEST_POSTGRES to run the database-backed backend tests."
            exit 0
            ;;
        *)
            echo "Unknown option: $1"
            exit 1
            ;;
    esac
done

# Track results
declare -a PASSED=()
declare -a FAILED=()
declare -a SKIPPED=()

# Print section header
print_header() {
    if [[ "$QUIET" != "true" ]]; then
        echo ""
        echo -e "${BLUE}══════════════════════════════════════════════════════════════${NC}"
        echo -e "${BLUE}  $1${NC}"
        echo -e "${BLUE}══════════════════════════════════════════════════════════════${NC}"
    fi
}

# Print result
print_result() {
    local name=$1
    local status=$2
    if [[ "$status" == "pass" ]]; then
        echo -e "${GREEN}✓ $name${NC}"
    elif [[ "$status" == "skip" ]]; then
        echo -e "${YELLOW}- $name (skipped)${NC}"
    else
        echo -e "${RED}✗ $name${NC}"
    fi
}

# Run a test suite: run_tests NAME DIRECTORY COMMAND...
run_tests() {
    local name=$1
    local dir=$2
    shift 2
    local cmd=("$@")

    print_header "$name"

    cd "$SCRIPT_DIR/$dir"

    local output
    local exit_code=0

    if [[ "$VERBOSE" == "true" ]]; then
        # Show full output
        "${cmd[@]}" || exit_code=$?
    else
        # Capture output, show on failure
        output=$("${cmd[@]}" 2>&1) || exit_code=$?

        if [[ $exit_code -ne 0 && "$QUIET" != "true" ]]; then
            echo "$output"
        fi
    fi

    if [[ $exit_code -eq 0 ]]; then
        PASSED+=("$name")
        print_result "$name" "pass"
    else
        FAILED+=("$name")
        print_result "$name" "fail"
    fi

    return 0  # Don't exit early, continue running other suites
}

# Skip a suite whose tool is missing: skip NAME REASON
skip() {
    print_header "$1"
    echo -e "${YELLOW}$2${NC}"
    SKIPPED+=("$1")
    print_result "$1" "skip"
}

# Check prerequisites
for tool in dotnet npm node python3; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo -e "${RED}$tool not found. Install the .NET 10 SDK, Node.js 22 and Python 3.10+.${NC}"
        exit 1
    fi
done

# Main execution
echo -e "${BLUE}Ayrport Test Runner${NC}"

# Backend (.NET). The database-backed tests need AYRPORT_TEST_POSTGRES (inherited from the environment).
if [[ -z "${AYRPORT_TEST_POSTGRES:-}" ]]; then
    echo -e "${YELLOW}AYRPORT_TEST_POSTGRES is not set: the database-backed backend tests will be skipped.${NC}"
fi
run_tests "Backend (.NET)" "backend" dotnet test Ayrport.slnx --nologo

# Frontend (Angular). Install dependencies on first run.
if [[ ! -d "$SCRIPT_DIR/spa/ayrport/node_modules" ]]; then
    (cd "$SCRIPT_DIR/spa/ayrport" && npm ci --no-audit --no-fund)
fi
run_tests "Frontend (Angular)" "spa/ayrport" bash -c \
    'npm run lint && npm run format:check && npm run typecheck && npm run i18n:check && npm test -- --watch=false'

run_tests "Studio starters, game replays and ZIPs" "." test/creation/check.sh

# SDK and desktop helper
run_tests "SDK (Node)" "." bash -c 'node --test sdk/javascript/*.test.mjs sdk/upload/*.test.mjs sdk/stories/bridge/*.test.mjs'
run_tests "Desktop uploads (Python)" "." python3 -I -B sdk/upload/test_desktop_upload.py
run_tests "Creators' downloads" "." python3 -I -B sdk/downloads.py --check
run_tests "SDK types" "." npx --yes --package typescript@5.9.3 tsc -p sdk/javascript

# End-to-end suite: lint and typecheck only. The scenarios need the full stack (test/e2e/run.sh).
if [[ ! -d "$SCRIPT_DIR/test/e2e/node_modules" ]]; then
    (cd "$SCRIPT_DIR/test/e2e" && npm ci --no-audit --no-fund)
fi
run_tests "End-to-end tooling (lint, typecheck)" "test/e2e" bash -c 'npm run lint && npm run typecheck'

# CI requires the schema validator and Chromium. Local authors can install either independently.
has_jsonschema=false
if python3 -c 'from jsonschema import Draft202012Validator' >/dev/null 2>&1; then
    has_jsonschema=true
    run_tests "Studio game schemas" "." python3 -B test/creation/kits/schema.py
    run_tests "Stories authoring and templates" "." python3 -B -m unittest discover -s sdk/stories -v
else
    skip "Studio game schemas, Stories authoring and reader" "Activate a virtual environment and run python3 -m pip install -r sdk/stories/requirements.txt."
fi

if [[ -n "${BROWSER_EXECUTABLE:-}" ]] || (cd "$SCRIPT_DIR/test/e2e" && node -e \
    'process.exit(require("node:fs").existsSync(require("@playwright/test").chromium.executablePath()) ? 0 : 1)'); then
    run_tests "Ember input and WebGL recovery (Chromium)" "." node test/creation/ember/browser.mjs
    if [[ "$has_jsonschema" == true ]]; then
        run_tests "Stories reader (Chromium)" "." bash -c \
            'node --test --test-concurrency=1 sdk/stories/reader/*.test.mjs sdk/stories/test/*.test.mjs'
    fi
else
    skip "Chromium checks" "Set BROWSER_EXECUTABLE or run (cd test/e2e && npx playwright install chromium)."
fi

# Helm chart: lint every ci/ values file, then the behaviour checks.
if command -v helm >/dev/null 2>&1; then
    run_tests "Helm chart" "." bash -c '
        set -euo pipefail
        for values in charts/ayrport/ci/*-values.yaml; do
            helm lint charts/ayrport --strict --values charts/ayrport/ci/base.yaml --values "$values"
        done
        charts/ayrport/ci/template-assertions.sh'
else
    skip "Helm chart" "helm not found: install Helm 3.8 or later to check the chart."
fi

# Compose files: each stack must parse.
if command -v docker >/dev/null 2>&1 && docker compose version >/dev/null 2>&1; then
    run_tests "Compose files" "." bash -c '
        set -euo pipefail
        docker compose -f compose.yaml config -q
        docker compose -f compose.yaml -f test/e2e/compose.e2e.yaml config -q
        docker compose -f compose.yaml -f test/e2e/compose.e2e.yaml -f test/load/compose.load.yaml config -q'
else
    skip "Compose files" "docker compose not found: install Docker to check the compose files."
fi

# Summary
echo ""
echo -e "${BLUE}══════════════════════════════════════════════════════════════${NC}"
echo -e "${BLUE}  Summary${NC}"
echo -e "${BLUE}══════════════════════════════════════════════════════════════${NC}"
echo ""

if [[ ${#PASSED[@]} -gt 0 ]]; then
    echo -e "${GREEN}Passed (${#PASSED[@]}):${NC}"
    for suite in "${PASSED[@]}"; do
        echo -e "  ${GREEN}✓ $suite${NC}"
    done
fi

if [[ ${#SKIPPED[@]} -gt 0 ]]; then
    echo ""
    echo -e "${YELLOW}Skipped (${#SKIPPED[@]}):${NC}"
    for suite in "${SKIPPED[@]}"; do
        echo -e "  ${YELLOW}- $suite${NC}"
    done
fi

if [[ ${#FAILED[@]} -gt 0 ]]; then
    echo ""
    echo -e "${RED}Failed (${#FAILED[@]}):${NC}"
    for suite in "${FAILED[@]}"; do
        echo -e "  ${RED}✗ $suite${NC}"
    done
    echo ""
    echo -e "${RED}Some tests failed. Run with -v for detailed output.${NC}"
    exit 1
fi

echo ""
echo -e "${GREEN}All tests passed!${NC}"
exit 0
