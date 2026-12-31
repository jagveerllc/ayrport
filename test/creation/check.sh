#!/usr/bin/env bash
# Portable checks of the tools that make, check and restore a release. They need Python 3.10 or newer, Node and the web
# app's packages (npm ci in spa/ayrport). The checks that need a browser are in test/artifacts.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
python3 -I -B tools/artifacts/test_artifact.py
python3 -I -B tools/artifacts/test_storage.py
python3 -I -B sdk/upload/test_desktop_upload.py
python3 -I -B deploy/artifact-builds/test_gateway.py
python3 -I -B deploy/artifact-builds/test_render.py
node --test tools/agent/*.test.mjs
# The version of the build workers, whose output this compares byte by byte.
npx --yes --package node@24.22.3 python3 -I -B tools/build/test_runner.py
bash test/artifacts/check-catalog.sh
