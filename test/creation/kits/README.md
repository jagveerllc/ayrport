# Game creator integration checks

Use Node 24 after installing the SPA dependencies. Review any change to a published runtime as
a compatibility change. Keep old runtime bytes and identifiers available for retained projects.
For a new version, include its digest in check-pins.mjs, then run it with --write and review the
generated diff. The runtime, launcher, document, license and SDK are all pinned.

Build the processor and API, install Python Playwright and Chromium, then run these commands
from the repository root with a fresh output directory. The last check needs the local API on
localhost:18061, its development wildcard game hosts on the same port and Projects__Enabled=true.
Set GameDelivery__AppOrigin=http://localhost:18061 and GameDelivery__Port=18061 for that check.

```sh
out=$(mktemp -d)
node test/creation/kits/build.mjs "$out/build.zip"
dotnet backend/Ayrport.Processor/bin/Debug/net10.0/Ayrport.Processor.dll "$out/build.zip" "$out/processed"
python3 test/creation/kits/round.py "$out/processed"
dotnet backend/Ayrport.Processor/bin/Debug/net10.0/Ayrport.Processor.dll "$out/build.zip.paid" "$out/demo"
python3 test/creation/kits/round.py "$out/demo"
dotnet backend/Ayrport.Processor/bin/Debug/net10.0/Ayrport.Processor.dll "$out/build.zip.ember.paid" "$out/ember-demo"
python3 test/creation/kits/round.py "$out/ember-demo"
python3 test/creation/kits/practice.py "$out/build.zip.ember"
python3 test/creation/kits/practice.py "$out/build.zip"
```

The browser replay controls the animation clock for reproducibility. The practice test uses
the browser clock and the actual API origin checks. Neither test is a frame-rate benchmark.

To check an end-to-end save against the local test stack, set
`AYRPORT_PROJECT_ZIP="$out/build.zip"` and run the stack suite's
`creation-project.spec.ts` with projects enabled. It uploads the reproducible
build once, verifies the private source digest, checks viewer denial and
redeems a launch for the exact processed version.
