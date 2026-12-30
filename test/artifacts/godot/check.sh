#!/usr/bin/env bash
# Needs the Godot 4.7.2 single-threaded Web templates and test/e2e's Playwright.
# BROWSER_EXECUTABLE can point to system Chromium.
set -euo pipefail
cd "$(dirname "$0")"
godot="${GODOT_BIN:-godot}"
version=$("$godot" --version)
[[ $version == 4.7.2.* ]] || { echo "Expected Godot 4.7.2, got $version" >&2; exit 1; }
build=$(mktemp -d)
trap 'rm -rf "$build"' EXIT
export XDG_CONFIG_HOME="$build/config"
mkdir -p "$XDG_CONFIG_HOME" "$build/site"
cp -R scene "$build/scene"
"$godot" --headless --path "$build/scene" --editor --quit
"$godot" --headless --path "$build/scene" --export-release Web "$build/site/lamp.html"
node play.mjs "$build/site"
