#!/usr/bin/env bash
# Offline profile checks. Never source the operator's .env or contact a provider.
set -euo pipefail
cd "$(dirname "$0")/.."
profile() {
  local -a overlays=()
  for name in "$@"; do overlays+=(-f "deploy/compose.$name.yaml"); done
  env -i PATH="$PATH" HOME="$HOME" ACCOUNTS_ISSUER=https://login.example.invalid \
    ARTIFACT_BUILD_GATEWAY=https://build.example.invalid/ ARTIFACT_BUILD_TOKEN=build-fixture \
    docker compose --env-file /dev/null -f compose.yaml "${overlays[@]}" config --format json |
    python3 -I -c '
import json, sys
services = json.load(sys.stdin)["services"]
api = services["backend"]["environment"]
profiles = sys.argv[1:]
def require(test, message):
    if not test:
        raise SystemExit(message)
require(api["Projects__Enabled"] == "true", "missing manual Studio")
require(not any(k.startswith("Stories__") for k in api), "retired story settings")
require(("builds" in profiles) == ("ArtifactBuilds__Token" in api), "wrong builds credentials")
for key in ["ArtifactBuilds__Token", "Ai__ApiKey"]:
    require(all(key not in v.get("environment", {}) for k, v in services.items() if k != "backend"), f"{key} outside API")
print("ok", "manual", *profiles)
' "$@"
}
profile
profile builds
if env -i PATH="$PATH" HOME="$HOME" docker compose --env-file /dev/null -f compose.yaml \
    -f deploy/compose.builds.yaml config --quiet >/dev/null 2>&1; then
  echo "builds unexpectedly accepted missing credentials" >&2
  exit 1
fi
