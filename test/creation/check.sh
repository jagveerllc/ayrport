#!/usr/bin/env bash
# Portable checks of the tools that build projects, and that check and restore stored files. They need Python 3.10 or newer with PyYAML, Node and the web
# app's packages (npm ci in spa/ayrport).
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
python3 -I -B tools/artifacts/test_storage.py
python3 -I -B deploy/artifact-builds/test_gateway.py
python3 -I -B deploy/artifact-builds/test_render.py
# The version of the build workers, whose output this compares byte by byte.
npx --yes --package node@24.22.3 python3 -I -B tools/build/test_runner.py
