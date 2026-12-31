# Universal artifact acceptance

The cutover targets a fresh schema 3 catalog. Use an isolated PostgreSQL database, a local Accounts stand-in and synthetic titles. Keep customer data, credentials, tickets and private source out of test artifacts. Older format-specific suites from d751d20 describe a retired implementation. Their access and retention requirements still apply to the single format.

| Scenario | Required observation | Check |
| --- | --- | --- |
| Create a still and a poem | Original pixels, description, line breaks and text survive offline packaging | `node test/artifacts/check-creations.mjs` |
| Read with and without storage | Narration plays, an edited paragraph invalidates the recording and the reader remains accessible | `node test/artifacts/reader/check.mjs` |
| Play music and a film | Audio follows the controls, captions and seeking work with no outside host | `node test/artifacts/audio/check.mjs`, `bash test/artifacts/check-video.sh` |
| Build games | All four Godot exports pass inspection. Play both 3D charts by touch and jump by keyboard and touch in 2D | `bash test/artifacts/godot/check-starters.sh` |
| Combine media | Launch The Last Ferry privately, then publish and open it anonymously on a touch viewport | `multimedia.spec.ts` |
| Recover an edit | Restore an earlier project, review a proposed edit and undo it. A changed draft prompts comparison | `artifact-workspace.spec.ts` and Angular artifact specs |
| Revoke access | Canceled previews stop serving files. Testing alone does not activate a version | `artifact-test.spec.ts`, `artifact-preview.spec.ts` |
| Sell a work | Guest samples remain independent, withdrawn versions refuse new sales and buyer access is checked anew | [Marketplace checks](../../docs/paid-artifacts.md) |

Run commands from the repository root. Install the locked dependencies in `test/e2e` and the matching Playwright Chromium, or set `BROWSER_EXECUTABLE` to a local Chromium executable. Install FFmpeg with libflite, libvorbis and libvpx for the narration and film fixtures. Use Godot 4.7.2 with matching Web templates and set `GODOT_BIN` if needed. The game checks instrument temporary copies only. A simulated model response exercises review and undo in the workspace test. It does not demonstrate provider connectivity.

```sh
test/creation/check.sh
bash test/artifacts/check-catalog.sh
backend/scripts/check-migrations.sh
dotnet test backend/Ayrport.slnx
test/e2e/run.sh -- multimedia.spec.ts artifact-workspace.spec.ts artifact-test.spec.ts artifact-preview.spec.ts statistics.spec.ts explore.spec.ts
```

Set `AYRPORT_TEST_POSTGRES` to the disposable instance. A skipped database or GPU test is inconclusive. Record the tested revisions, image digests, configuration, browser, viewport, counts and any omitted checks. Repeat on real devices. See the [release gates](../../docs/rollout.md) before enabling a capability.
