#!/usr/bin/env bash
# Offline profile checks. Never source the operator's .env or contact a provider.
set -euo pipefail
cd "$(dirname "$0")/.."
profile() {
  local -a overlays=()
  for name in "$@"; do overlays+=(-f "deploy/compose.$name.yaml"); done
  env -i PATH="$PATH" HOME="$HOME" ACCOUNTS_ISSUER=https://login.example.invalid \
    ARTIFACT_BUILD_GATEWAY=https://build.example.invalid/ ARTIFACT_BUILD_TOKEN=build-fixture \
    ASSISTANT_ENDPOINT=https://broker.example.invalid/runs ASSISTANT_PROVIDER=Test ASSISTANT_MODEL=fixture \
    ASSISTANT_TOKEN=assistant-fixture ASSISTANT_DISCLOSURE=Test ASSISTANT_WORKSPACE=demo ASSISTANT_MAX_COST_MICROS=500 \
    MEDIA_ENDPOINT=https://media.example.invalid/render MEDIA_API_KEY=media-fixture MEDIA_MODEL=fixture \
    MEDIA_DISCLOSURE=Test MEDIA_WORKSPACE=demo MEDIA_MAX_COST_MICROS=1000 \
    PROVIDER_INSTALLATION_MICROS=5000 PROVIDER_WORKSPACE_MICROS=5000 PROVIDER_PERSON_MICROS=5000 \
    docker compose --env-file /dev/null -f compose.yaml "${overlays[@]}" config --format json |
    python3 -I -c '
import json, sys
services = json.load(sys.stdin)["services"]
api = services["backend"]["environment"]
profiles = sys.argv[1:]
def require(test, message):
    if not test:
        raise SystemExit(message)
require(api["Projects__Enabled"] == "true" and api["Catalog__EnabledKinds__0"] == "game", "missing manual Studio")
require(not any(k.startswith("Stories__") for k in api), "retired story settings")
for mode, key in [("builds", "ArtifactBuilds__Token"), ("assistant", "Suggestions__Token"),
                  ("media", "StudioMedia__Jobs__ApiKey")]:
    require((mode in profiles) == (key in api), f"wrong {mode} credentials")
    require(all(key not in v.get("environment", {}) for k, v in services.items() if k != "backend"),
            f"{mode} credentials outside API")
require((api["Suggestions__Enabled"] == "true") == ("assistant" in profiles), "wrong assistant state")
require((api["StudioMedia__Jobs__Enabled"] == "true") == ("media" in profiles), "wrong media state")
require(("ProviderBudget__PersonMicros" in api) == bool({"assistant", "media"}.intersection(profiles)),
        "wrong spending profile")
print("ok", "manual", *profiles)
' "$@"
}
profile
for name in builds assistant media; do
  profile "$name"
  if env -i PATH="$PATH" HOME="$HOME" docker compose --env-file /dev/null -f compose.yaml \
      -f "deploy/compose.$name.yaml" config --quiet >/dev/null 2>&1; then
    echo "$name unexpectedly accepted missing credentials" >&2
    exit 1
  fi
done
profile builds assistant media
