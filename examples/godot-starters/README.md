# Godot projects for Ayrport

Open any one directory as an independent project in Godot 4.7.2. These examples are original to Ayrport. The scripts, scenes and programmatically drawn art are available under the [Apache License 2.0](../LICENSE). No external models, sounds, fonts, plugins or network services are required. The engine has [its own license and third-party notices](https://godotengine.org/license/). Carry those notices with redistributed exports.

| Directory | Try it | Change it |
| --- | --- | --- |
| blank-2d | Plant a lily with a tap, or move the ring with arrows and press Space. | Edit the drawing code in main.gd. |
| blank-3d | Tap or press Space to recolor a stone. | Adjust its geometry, camera and light in main.gd. |
| platformer-2d | Collect floating sparks, then enter the gate. Use arrows and Space or touch left, right and jump. | Change the second crossing in summit.gd without disturbing harbor.gd. |
| adventure-3d | Sail near all the beacons with arrows or tap the water to set a course. | Change the second chart in delta.gd without disturbing channel.gd. |

The two challenges use persistent map IDs. Keep those IDs and the script UID files when renaming or moving a level. The browser window emits a local event such as `challenge:harbor:complete`. Its purpose is presentation. It grants no trusted score, purchase or right of access.

## Export a project

Install the matching 4.7.2 Web templates. From the repository root, using only your own trusted source, try the example below. Use a fresh output directory outside the source tree. The supplied Web preset has thread support and web app installation turned off.

```sh
source_dir=examples/godot-starters/platformer-2d
build=$(mktemp -d)
godot --headless --path "$source_dir" --editor --quit
godot --headless --path "$source_dir" --export-release Web "$build/index.html"
cp "$source_dir/ayrport-game.json" "$build/"
python3 -I tools/artifacts/artifact.py pack "$build" --out crossing.zip
```

Keep the .godot import cache, credentials and editor settings out of project archives. Test the release in a WebGL 2 browser. From an Ayrport checkout with the end-to-end dependencies installed, run `test/artifacts/godot/check-starters.sh` to copy all four examples, edit level two in the platformer copy, load each project, export single-threaded Web, validate its packaging and exercise the platformer with both keyboard and touch in Chromium.
