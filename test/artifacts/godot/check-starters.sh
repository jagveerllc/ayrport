#!/usr/bin/env bash
# Build copies, never the creator's working tree. Requires Godot 4.7.2 and Web templates.
set -euo pipefail
cd "$(dirname "$0")/../../.."
godot="${GODOT_BIN:-godot}"
[[ $("$godot" --version) == 4.7.2.* ]] || { echo 'Expected Godot 4.7.2' >&2; exit 1; }
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
export XDG_CONFIG_HOME="$root/config"
mkdir -p "$XDG_CONFIG_HOME"

for starter in blank-2d blank-3d adventure-3d platformer-2d; do
    echo "Building $starter"
    project="$root/$starter"
    mkdir "$project" "$root/site"
    cp examples/godot-starters/"$starter"/* "$project/"
    if [[ "$starter" == adventure-3d ]]; then
        # Instrument this copy only. Wait for each actual collision instead of assuming a frame rate.
        sed -i '/^            lit += 1$/a\            Challenge.emit(MAPS[level].ID, "lit")' "$project/main.gd"
    elif [[ "$starter" == platformer-2d ]]; then
        # Change terrain in level two and check the first level is unchanged.
        sed -i 's/428, 290, 112/428, 285, 128/' "$project/summit.gd"
        grep -q '428, 285, 128' "$project/summit.gd"
    fi
    log="$root/$starter.log"
    "$godot" --headless --path "$project" --editor --quit > "$log" 2>&1
    "$godot" --headless --path "$project" --quit-after 3 >> "$log" 2>&1
    "$godot" --headless --path "$project" --export-release Web "$root/site/index.html" >> "$log" 2>&1
    if grep -a -F 'ERROR:' "$log"; then cat "$log" >&2; exit 1; fi
    cp "$project/ayrport-game.json" "$root/site/"
    python3 -I tools/artifacts/artifact.py pack "$root/site" --out "$root/release.zip"
    if [[ "$starter" == adventure-3d ]]; then
        node test/artifacts/godot/play-starter.mjs "$root/site" "$starter"
    elif [[ "$starter" == platformer-2d ]]; then
        cmp "$project/harbor.gd" examples/godot-starters/platformer-2d/harbor.gd
        node test/artifacts/godot/play-starter.mjs "$root/site"
    fi
    rm -rf "$root/site" "$root/release.zip"
done
