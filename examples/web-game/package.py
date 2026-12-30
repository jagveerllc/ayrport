"""Build a free multimedia example without installing third-party dependencies."""
import argparse
import json
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--gamelets", action="store_true", help="Include an independent Explore challenge.")
options = parser.parse_args()
source = Path(__file__).resolve().parent
output = source / "dist" / ("rocket-run-gamelets.zip" if options.gamelets else "rocket-run.zip")
output.parent.mkdir(exist_ok=True)
manifest = json.loads((source / "ayrport-game.json").read_text())
roots = [""]
if options.gamelets:
    manifest["previews"] = [dict(slug="quick-catch", mode="challenge", title="Quick Catch",
                                objective="Catch three rockets in 20 seconds.", durationSeconds=20)]
    roots.append("previews/quick-catch/")

with ZipFile(output, "w", ZIP_DEFLATED) as archive:
    archive.writestr("ayrport-game.json", json.dumps(manifest))
    for root in roots:
        for name in ("index.html", "game.mjs", "gamelet.mjs", "style.css"):
            archive.write(source / name, root + name)
        archive.write(source.parents[1] / "sdk/javascript/ayrport.v2.js", root + "ayrport.v2.js")
print(output)
