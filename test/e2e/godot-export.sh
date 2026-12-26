#!/usr/bin/env bash
#
# Exports the Godot cloud save demo (examples/cloud-save-demo) with Godot's Web template and packs it the way a
# publisher would (the Ayrport add-on's export plugin adds the SDK and the manifest, then a ZIP), for
# specs/stack/publish-godot.spec.ts. run.sh calls it when Godot is installed.
#
# Usage: test/e2e/godot-export.sh [output.zip]      (default: test/e2e/.build/cloud-save-demo.zip)
#
# Godot is $GODOT_BIN, else `godot` or `godot4` on PATH, with the Web export templates of its own version installed
# (Godot's export template manager, or web_nothreads_*.zip from the release's export_templates.tpz in Godot's
# export_templates/<version> directory). Exit codes: 0 when the ZIP was written, 1 when the export failed, 3 when
# Godot isn't installed.

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PROJECT="$ROOT/examples/cloud-save-demo"
OUT="${1:-$ROOT/test/e2e/.build/cloud-save-demo.zip}"

godot="${GODOT_BIN:-$(command -v godot || command -v godot4 || true)}"
if [[ -z "$godot" ]]; then
    echo "Godot not found: install Godot 4 with its Web export templates, or set GODOT_BIN" >&2
    exit 3
fi

build="$(mktemp -d)"
log="$build.log"
trap 'rm -rf "$build" "$log"' EXIT

fail() {
    echo "$1" >&2
    cat "$log" >&2
    exit 1
}

echo "Exporting examples/cloud-save-demo with $("$godot" --version 2>/dev/null | head -n 1)"
# The first run imports the project (its .godot/ cache, which git ignores); the export needs it.
"$godot" --headless --path "$PROJECT" --editor --quit >"$log" 2>&1 || fail "Godot could not import the project"
"$godot" --headless --path "$PROJECT" --export-release Web "$build/index.html" >"$log" 2>&1 \
    || fail "Godot could not export the project (are the Web export templates installed?)"
for file in index.html index.js index.wasm index.pck; do
    [[ -s "$build/$file" ]] || fail "The export has no $file (are the Web export templates installed?)"
done
for file in ayrport-game.json ayrport.v2.js ayrport-godot.v2.js; do
    [[ -s "$build/$file" ]] || fail "The export has no $file (is the Ayrport add-on enabled?)"
done
grep -q '<script src="ayrport-godot.v2.js"></script>' "$build/index.html" \
    || fail "The export's index.html doesn't load the Ayrport SDK (is the Ayrport add-on enabled?)"
mkdir -p "$(dirname "$OUT")"
python3 - "$build" "$OUT" <<'PY'
import os, sys, zipfile
build, out = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as archive:
    for name in sorted(os.listdir(build)):
        archive.write(os.path.join(build, name), name)
PY
echo "Wrote ${OUT#"$ROOT"/}"
