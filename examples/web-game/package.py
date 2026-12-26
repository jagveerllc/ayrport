"""Build a v2 upload without requiring an engine or third-party dependencies."""
import argparse
import json
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--gamelets", action="store_true", help="Include a timed Rocket Run challenge.")
options = parser.parse_args()
source = Path(__file__).resolve().parent
output = source / 'dist' / ('rocket-run-gamelets.zip' if options.gamelets else 'rocket-run.zip')
output.parent.mkdir(exist_ok=True)
with ZipFile(output, 'w', ZIP_DEFLATED) as archive:
    if options.gamelets:
        manifest = json.loads((source / 'ayrport-game.json').read_text())
        manifest['gamelets'] = [dict(slug='quick-catch', title='Quick Catch',
                                     objective='Catch three rockets in 20 seconds.', durationSeconds=20)]
        archive.writestr('ayrport-game.json', json.dumps(manifest))
        archive.write(source / 'gamelet.mjs', 'gamelet.mjs')
    else:
        archive.write(source / 'ayrport-game.json', 'ayrport-game.json')
    for name in ('index.html', 'game.mjs', 'style.css'):
        archive.write(source / name, name)
    archive.write(source.parents[1] / 'sdk' / 'javascript' / 'ayrport.v2.js', 'ayrport.v2.js')
print(output)
