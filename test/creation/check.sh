#!/usr/bin/env bash
# Run the Studio checks that use only Node and the installed spa/ayrport dependencies.
# An optional ZIP path (relative to the repository root) keeps the builds for the stack tests.
set -euo pipefail
if [[ $# -gt 1 || ${1:-} == -* ]]; then
    echo "Usage: $0 [output.zip]" >&2
    exit 2
fi
cd "$(dirname "${BASH_SOURCE[0]}")/../.."

node --test test/creation/*.test.mjs test/creation/*/*.test.mjs
node test/creation/ember/validation.mjs
# build.mjs imports check-pins.mjs before compiling either kit.
node test/creation/kits/build.mjs "$@"
