# Game creator integration checks

Use Node 22.22.3+ or 24.15+ with the SPA dependencies installed. Run `test/creation/check.sh`
for the starter inventory, game replays, launcher messages, runtime checks and reproducible ZIPs.
Run `python3 test/creation/kits/schema.py` with the Story tools’ Python dependencies.

Review any change to a released runtime for compatibility. Keep prior runtime bytes and
identifiers available for retained projects. For a reviewed revision, run the following
commands in order. The first refreshes the editor and server pins. The second uses the actual
editor to regenerate the two free ZIP file inventories checked by the API tests. Review the
diff for both kits and rerun `RemixKitTests` before merging.

```sh
node test/creation/kits/check-pins.mjs --write
node test/creation/kits/build.mjs --write-fixtures
test/creation/check.sh
```

Build the processor and API, install Python Playwright and Chromium, then run these commands
from the repository root with a fresh output directory. The practice checks need the local API on
localhost:18061, its development wildcard game hosts on the same port and Projects__Enabled=true.
Set GameDelivery__AppOrigin=http://localhost:18061 and GameDelivery__Port=18061 for that check.

```sh
out=$(mktemp -d)
node test/creation/kits/build.mjs "$out/build.zip"
dotnet backend/Ayrport.Processor/bin/Debug/net10.0/Ayrport.Processor.dll "$out/build.zip" "$out/processed"
python3 test/creation/kits/round.py "$out/processed"
dotnet backend/Ayrport.Processor/bin/Debug/net10.0/Ayrport.Processor.dll "$out/build.zip.ember" "$out/ember"
python3 test/creation/kits/round.py "$out/ember"
dotnet backend/Ayrport.Processor/bin/Debug/net10.0/Ayrport.Processor.dll "$out/build.zip.paid" "$out/demo"
python3 test/creation/kits/round.py "$out/demo"
dotnet backend/Ayrport.Processor/bin/Debug/net10.0/Ayrport.Processor.dll "$out/build.zip.ember.paid" "$out/ember-demo"
python3 test/creation/kits/round.py "$out/ember-demo"
python3 test/creation/kits/practice.py "$out/build.zip.ember"
python3 test/creation/kits/practice.py "$out/build.zip"
```

The browser replay controls the animation clock for reproducibility. The practice test uses
the browser clock and the actual API origin checks. Neither test is a frame-rate benchmark.

## Check a saved project with the real processor

The [stack runner](../../e2e/README.md) and Cloud Build both enable projects in the test stack
and build fresh Lantern and Ember ZIPs with their sources. For each kit the test saves the draft, uploads the ZIP, checks
the release's source and digest, and compares the private preview's HTML, launcher and runtime with the
original bytes. A Viewer must get a 404 for both source and preview.

To run only this scenario with Compose, use `test/e2e/run.sh -- specs/stack/creation-project.spec.ts`.

For an API already running locally with the settings above, use a test instance connected to
the Accounts stand-in on port 18063 with publishing enabled. Install the test tools once with
`(cd test/e2e && npm ci)`. This command uses the ZIP and adjacent JSON file from the first
step above and runs just this scenario without the Compose log check.

```sh
(cd test/e2e && APP=http://localhost:18061 HTTP_PORT=18061 ACCOUNTS=http://localhost:18063 \
  AYRPORT_PROJECT_ZIP="$out/build.zip" \
  npx playwright test --config specs/stack --timeout=180000 creation-project.spec.ts)
```
