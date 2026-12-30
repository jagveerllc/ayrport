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

Run the [game kit checks](../test/creation/kits/README.md) against the actual editor build,
including both paid gamelet packages. Run the backend tests below with PostgreSQL for
draft conflicts, media recovery, provider limits, permission withdrawal and copy creation.
The browser fixtures cover creation, editing, publication review and mobile remix consent.
The [compatibility checks](../test/creation/compatibility.md) cover uploads and external
assistants. Use synthetic work and a test workspace.

Keep external providers off during these checks. The [pilot protocol](../test/creation/README.md)
covers device performance and creator trials separately. Passing a replay on a simulated
clock does not measure frame delivery on a phone.

## Backend

Run the backend suite against a disposable PostgreSQL database for the access, launch, save, game services,
Accounts and migration tests:

```sh
docker compose up -d --wait postgres
AYRPORT_TEST_POSTGRES='Host=localhost;Port=5436;Database=ayrport_test;Username=ayrport;Password=ayrport' \
  ./test.sh
```

Without `AYRPORT_TEST_POSTGRES` the PostgreSQL tests are reported as skipped. Name a
dedicated database: the tests write to it, and create temporary ones next to it, so the user needs `CREATEDB`.

Where to look for a behaviour:

| Area | Tests |
|---|---|
| Launches, game files, saves and ETags, access loss | `PlayerApiPostgresTests`, `SaveHandlersTests`, `PlayerDataPostgresTests` |
| Publishing, replacement releases, moderation | `PublicReleaseWorkflowPostgresTests`, `ReportableContentPostgresTests`, `HiddenTitleDeliveryPostgresTests`, `GamePackageInspectorTests` |
| Story publishing, advisory controls and isolated launches | `StoryPublicationTests`, `StoryExcerptTests`, `StoryManifestTests` |
| Explore's feed: every kind takes turns, the orders, what people leave out, and cursors | `ExploreFeedTests`, `ExploreChoiceTests`, `ExploreCursorTests` |
| Processing and verification | `HostedArtifactExtractorTests`, `HostedPackageProcessingPostgresTests` |
| Brotli copies of release files | `BrotliDeliveryPostgresTests`, `ReleaseEncodingsTests` |
| Shared library redirects, cache headers and access checks | `SharedLibraryDeliveryTests` |
| Quotas and retention | `PublishingQuotaPostgresTests`, `RetentionPostgresTests` |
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
node --test sdk/javascript/*.test.mjs sdk/upload/*.test.mjs sdk/stories/bridge/*.test.mjs
python3 -I -B sdk/upload/test_desktop_upload.py
python3 -I -B sdk/downloads.py --check
```

The [Stories tests](../sdk/stories/README.md#verify) exercise the authoring commands,
reader bookmarks, isolated excerpt handoffs and accessible alternatives. The bridge tests and declarations always
run. For the Python checks, run `python3 -m pip install -r sdk/stories/requirements.txt` in a virtual environment
and keep it active for `./test.sh`. Run `(cd test/e2e && npm ci && npx playwright install chromium)` or set
`BROWSER_EXECUTABLE` to a Chromium executable to include the reader browser checks. CI requires all of these checks.

Creator studio's downloads (`spa/ayrport/public/sdk`) are copies: after changing the SDK, the Godot add-on, the Story
tools, the pipeline uploader or the sample game, run `python3 sdk/downloads.py`.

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
