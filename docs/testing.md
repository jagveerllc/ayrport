---
title: Testing Ayrport
description: "The test suites, what each one covers, and how to run them."
---

`./test.sh` runs the backend tests, SPA lint, type checking and tests, the SDK and uploader tests, and the
end-to-end tooling checks. The desktop upload tests need Python 3.10 or later. Install Helm and Docker Compose to
include the chart and Compose checks. CI also builds the images and runs kubeconform, the
[Chromium checks with API fixtures](../test/e2e/README.md#browser-checks-without-compose) and the
[Compose smoke test](#compose-smoke-test). The [end-to-end suite](#end-to-end-tests) needs the full stack and runs
with its own command. CI runs it too, without the scenario that needs Godot.

## Creator Studio

Run these checks in the repository root with synthetic content. Keep live providers disabled.

```sh
test/creation/check.sh
python3 -I tools/artifacts/artifact.py pack examples/artifacts/the-last-ferry --out ferry.zip
python3 -I tools/artifacts/artifact.py check ferry.zip
```

Use the [schema tests](../spec/artifacts/README.md#verification), the [Studio checks](../test/creation/README.md)
and [build recipes](../tools/build/README.md) for deeper validation. The browser checks of the examples are in [test/artifacts](../test/artifacts/): CI runs all but the Godot
export's, `test/artifacts/godot/check.sh`.
Measure frame pacing and input on target devices separately. Browser emulation is insufficient
for a performance or device certification.

## Backend

Run the backend suite against a disposable PostgreSQL database for the access, launch, save, game services,
Accounts and migration tests:

```sh
docker compose up -d --wait postgres
AYRPORT_TEST_POSTGRES='Host=localhost;Port=5436;Database=ayrport_test;Username=ayrport;Password=ayrport' \
  ./test.sh
```

Without `AYRPORT_TEST_POSTGRES` the PostgreSQL tests are reported as skipped, and without `psql` those of the operators'
scripts. Name a dedicated database: the tests write to it, and create temporary ones next to it, so the user needs `CREATEDB`.

Where to look for a behaviour:

| Area | Tests |
|---|---|
| Launches, game files, saves and ETags, access loss | `PlayerApiPostgresTests`, `SaveHandlersTests`, `PlayerDataPostgresTests` |
| Publishing, replacement releases, moderation | `PublicReleaseWorkflowPostgresTests`, `ReportableContentPostgresTests`, `HiddenTitleDeliveryPostgresTests`, `GamePackageInspectorTests` |
| Project source and assistant | `ArtifactSourcePostgresTests`, `ConnectorProjectTests`, `DraftAssistantTests`, `MediaJobTests` |
| Explore feed, order and cursors | `ExploreFeedTests`, `ExploreChoiceTests`, `ExploreCursorTests` |
| Reading `.ayr` files | `AyrCollectionTests`, with [the format's test collection](../test/fixtures/ayr-format/README.md), and `AyrFileTests` |
| Processing and verification | `HostedArtifactExtractorTests`, `HostedPackageProcessingPostgresTests` |
| Brotli copies of release files | `BrotliDeliveryPostgresTests`, `ReleaseEncodingsTests` |
| Shared library redirects, cache headers and access checks | `SharedLibraryDeliveryTests` |
| Quotas and retention | `PublishingQuotaPostgresTests`, `RetentionPostgresTests` |
| Starting over with an empty catalog | `ClearedCatalogPostgresTests` |
| Catalog, search, plays | `CatalogPagingPostgresTests`, `PlayStatsPostgresTests` |
| API keys | `ApiKeyTests` |
| Team access and share invitations | `TeamMembershipAccessPostgresTests`, `ShareInvitationsPostgresTests` |
| Accounts and its feeds | `AccountsWorkspaceAccessTests`, `ServingLossConsumerTests` |
| Game services, rooms, live events | `GameServicesTests`, `GamePreferencesValidationTests`, `RealtimeRecheckTests`, `LivePeersTests`, `BridgeCapabilitiesTests` |
| Settings and startup | `OptionsValidatorTests`, `StartupValidationTests`, `ExtraAppSettingsTests` |
| Problem codes are documented | `ProblemCodesDocumentedTests` |

Processor Jobs with Google Cloud Storage and a wildcard TLS game domain are covered by component tests only:
check them on your own cluster before accepting uploads ([self-hosting](self-hosting.md#publishing)).

## SPA, SDK and uploaders

```sh
(cd spa/ayrport && npm run lint && npm run typecheck && npm test -- --watch=false && npm run build)
node --test sdk/javascript/*.test.mjs sdk/upload/*.test.mjs
python3 -I -B sdk/upload/test_desktop_upload.py
python3 -I -B sdk/downloads.py --check
```

Creator Studio downloads in `spa/ayrport/public/sdk` are generated. After changing
the SDK, add-on, pipeline uploader or sample, run `python3 sdk/downloads.py`.
The stack tests `artifact-workspace.spec.ts`, `artifact-test.spec.ts`, `artifact-preview.spec.ts`
and `multimedia.spec.ts` exercise editable projects, version review, preview isolation and playback.

The SDK tests cover `ayrport.v2.js` and the CI uploader (against a fake that answers each call in turn). The
desktop uploader's tests run the downloadable script offline against a simulated issuer and Ayrport server: ZIP
safety, sign-in, redirects, grant revocation and upload polling. The end-to-end `pipeline` spec runs the CI
uploader against the stack.

## Catalog load

`test/load/` seeds the Compose stack with 2,000 public games and measures the catalog and a game's details
([load tests](../test/load/README.md)). `CatalogPagingPostgresTests` checks that following
the cursors gives every game once, in order.

## Packaging

The chart is checked with every values file in `charts/ayrport/ci/` (`helm lint --strict`, kubeconform; the exact
commands are in CONTRIBUTING.md) and `charts/ayrport/ci/template-assertions.sh`, which checks the values the chart
refuses, the secret keys each setting needs, that every mapped setting reaches the API, the migration Job's
settings, the processor's isolation, and game delivery routing and CSP.

## Compose smoke test

`scripts/compose-smoke.sh` runs against a stack of `compose.yaml` and `test/e2e/compose.e2e.yaml`: health,
`/api/config`, the web app's index, a large token that the proxy must let through, and the game domain, where the app and
its API don't exist. CI then runs every end-to-end scenario on the same stack.

## End-to-end tests

```sh
test/e2e/run.sh                     # Docker (Compose v2), Node.js 22.22.3+ (22.x) or 24.15+ (24.x), Python 3
test/e2e/run.sh -- specs/stack/saves.spec.ts    # one spec; --keep leaves the stack up, --down removes it
```

The suite drives the whole stack in headless Chromium, with a stand-in for Accounts that also signs people in. Run it
before merging changes to the API, sign-in, the player, the studio, sharing, moderation, game delivery, game services,
media, the Accounts client or player data. Its scenarios, ports and users are in
[test/e2e/README.md](../test/e2e/README.md).
