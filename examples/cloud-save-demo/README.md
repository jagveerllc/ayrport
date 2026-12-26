# Cloud save demo

This original, asset-free Godot project is available under the Apache License 2.0.
It adds stars to a counter, autosaves, loads after a browser restart and shows a conflict when another tab changes the same slot. It offers explicit cloud
or new-slot choices; it never overwrites a conflict automatically.

## Export

Use Godot 4 with the Web export templates installed. The project uses the
Compatibility renderer, no C#, no threads, no GDExtension and no PWA/service worker.
The [official Web export guide](https://docs.godotengine.org/en/stable/tutorials/export/exporting_for_web.html)
explains these browser requirements. It plays through Ayrport game services v2: the
[Ayrport add-on](../../sdk/godot/README.md) in `addons/ayrport` (the `Ayrport` autoload), which is enabled in
`project.godot` and packages the export for Ayrport. Run from the repository root:

```sh
/path/to/Godot --headless --path examples/cloud-save-demo --editor --quit
mkdir -p examples/cloud-save-demo-build
/path/to/Godot --headless --path examples/cloud-save-demo --export-release Web ../cloud-save-demo-build/index.html
(cd examples/cloud-save-demo-build && zip -r ../cloud-save-demo.zip .)
```

Alternatively, `test/e2e/godot-export.sh` exports and zips the demo using Godot and Python. Set `GODOT_BIN`
if Godot isn't on `PATH`. It writes `test/e2e/.build/cloud-save-demo.zip`. The end-to-end suite
uploads the ZIP, plays it and checks that a save made in one launch loads in the next. Keys **A** (add a star),
**S** (save) and **L** (load) do what the buttons do, and every status line is also printed, so it shows in the
browser console.

The add-on's export plugin copies `ayrport.v2.js` and `ayrport-godot.v2.js` next to `index.html`, loads them
before Godot starts and writes `ayrport-game.json`. Inspect the ZIP root: it must contain the manifest,
`index.html`, the Godot `.js`, `.wasm` and `.pck`, and the two Ayrport scripts. `addons/ayrport` is a copy of
`sdk/godot/addons/ayrport`; the SDK's tests fail when the two differ.

## Cross-origin browser test

From the repository root, run these commands in separate terminals to serve `test-host.html` and the exported build
on different ports.

```sh
python3 -m http.server 8000 --directory examples/cloud-save-demo
python3 -m http.server 8001 --directory examples/cloud-save-demo-build
```

Open `http://localhost:8000/test-host.html` and click **Launch**. The host uses
an iframe and a random launch nonce, and logs the game's loading progress and ready signal. Save, reload the page and
launch again, and open a second host tab for revision conflicts. **Invalidate launch** must make later save calls
fail. Inspect the browser console/network panel for unexpected account/API
requests from the game frame. The mock host keeps saves in browser local storage
to support this test; it is not persistent server storage or real entitlements.

Ayrport serves every launch from an origin of its own under a dedicated game domain,
uses short-lived launch and session credentials, and rechecks access on every bridge call.
This localhost test does not prove full production isolation or third-party-cookie
behavior. The bridge does not rely on cookies in the game frame.
