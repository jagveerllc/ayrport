# Wave 0.2 · Creator compatibility baseline

Reference revision `4b02ea78eae6b80066f636358496413cd70c9d0b`. Run from the Ayrport repository root. This suite makes new versions through the existing APIs using old file formats. An upgrade trial on titles retained across revisions is still required.

## Expected behavior

The [compatibility spec](../e2e/specs/stack/creation-compatibility.spec.ts) uses a separate Team for each kind. An Owner saves one private version. A Member opens it by release ID. A Viewer cannot save, preview, publish or export it. A visitor sees nothing until the Owner publishes, even after the audience changes to Public. Withdrawal removes public access and the Member can still export that version.

| Kind | Owner saves | Member previews and visitor opens after publication | Member exports after withdrawal |
|---|---|---|---|
| Game | Plain HTML ZIP via uploads | Game launch ticket redeemed on its own host, original HTML returned | ZIP containing the same HTML |
| Story | Plain HTML story ZIP via uploads | Story launch and original HTML on its own host | ZIP containing the same HTML |
| Poem | Edition with indentation, blank line, direction and excerpt | Exact text and excerpt | Schema 1 JSON with the same fields |
| Graphics (`image`) | Ready illustration ID and download choice | Edition and processed image | Schema 1 JSON including the media ID |
| Music (`track`) | Processed WAV test tone ID and lyrics | Edition and processed audio | Schema 1 JSON including the audio ID |

A Viewer receives 403 on ZIP upload and 404 on native edition creation, preview, publication and export. Exports are attachments with `no-store`. Native exports reference media IDs. Keep original media separately.

## Repeat the checks

Use Node.js 22.22.3+ (22.x) or 24.15+ (24.x), Python 3.10+ and the locked test dependencies. Offline checks cover the JavaScript SDK, bridge, simulated CI uploader and desktop uploader.

```sh
node --test sdk/javascript/*.test.mjs sdk/upload/*.test.mjs sdk/stories/bridge/*.test.mjs
python3 -I -B sdk/upload/test_desktop_upload.py
(cd test/e2e && npm run typecheck && npm run lint && npm test -- --list specs/stack/creation-compatibility.spec.ts)
```

For the live replay, use a disposable [Compose v2 test stack](../e2e/README.md#run-it) with Chromium and local hostname resolution. The test overlay enables all five kinds. The runner builds the stack, uses the Accounts stand-in and removes its volumes on exit. Use an unused project name and ports.

```sh
COMPOSE_PROJECT_NAME=ayrport-w0 E2E_GODOT=skip test/e2e/run.sh -- \
  specs/stack/creation-compatibility.spec.ts specs/stack/assistant.spec.ts \
  specs/stack/pipeline.spec.ts specs/stack/audiences.spec.ts \
  specs/stack/stories.spec.ts specs/stack/publish.spec.ts specs/stack/retention.spec.ts
```

- `assistant` saves every kind through MCP. The compatibility spec also calls each cached save tool and publish with read-only scope and expects refusal. MCP saves create versions separately from shared editor autosave.
- `pipeline` runs the SDK uploader with a permitted key, verifies version metadata and activation, then retries with a revoked key. `audiences` checks workspace roles and audience changes.
- `stories`, `publish` and `retention` cover reader choices, replacement builds, package contents and export after loss of publishing rights.

## Evidence

The offline SDK and bridge checks passed 72 tests and the desktop uploader passed 16 on Node.js 24.22.3 and Python 3.12.14. Type checking and lint passed and Playwright listed all six new tests. All six checks subsequently passed on the pre-expansion API at 4b02ea7 with the local processor, test Accounts issuer and PostgreSQL 17, covering game, story, poem, image and track. This run used direct loopback API access. Compose ingress and retained-title upgrade trials remain unverified. Record the source and target revisions, enabled kinds, test counts, failures and reruns for each installation. Keep tokens, release content and creator identifiers out of the report.
