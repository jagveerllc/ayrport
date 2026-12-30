#!/usr/bin/env bash
# Portable checks for the single Studio format. Browser checks live in test/artifacts.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
python3 -I -B tools/artifacts/test_artifact.py
python3 -I -B sdk/upload/test_desktop_upload.py
python3 -I -B tools/artifacts/test_storage.py
