"""Build a free multimedia example without installing third-party dependencies."""
import argparse
import json
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--gamelets", action="store_true", help="Include an independent Explore challenge.")
options = parser.parse_args()
source = Path(__file__).resolve().parent
files = {name: source / name for name in ("index.html", "game.mjs", "gamelet.mjs", "style.css")}
files["ayrport.v2.js"] = source.parents[1] / "sdk/javascript/ayrport.v2.js"
output = source / "dist" / ("rocket-run-gamelets.zip" if options.gamelets else "rocket-run.zip")
output.parent.mkdir(exist_ok=True)
manifest = json.loads((source / "ayrport-game.json").read_text())
if options.gamelets:
    # The challenge is the same page in a folder of its own. It loads the game's other files from the release.
    manifest["previews"] = [dict(slug="quick-catch", mode="challenge", title="Quick Catch",
                                objective="Catch three rockets in 20 seconds.", durationSeconds=20,
                                shared=[name for name in files if name != "index.html"])]
    files["previews/quick-catch/index.html"] = files["index.html"]

with ZipFile(output, "w", ZIP_DEFLATED) as archive:
    archive.writestr("ayrport-game.json", json.dumps(manifest))
    for name, path in files.items():
        archive.write(path, name)
print(output)
