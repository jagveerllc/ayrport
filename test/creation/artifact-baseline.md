# Pre-cutover control cases

Use these cases to verify access controls during replacement of the old formats. This inventory does not require preserving old files, tools or runtime adapters. Compare against Ayrport 0.59.0 (d751d20). Run the fixtures against a disposable database with a separate local Accounts stand-in and synthetic titles. Never archive bearer tokens, cookies, private source or customer data as evidence.

| Surface | Historical fixture and result | Owner of the decision |
|---|---|---|
| Game | An unlabelled HTML ZIP and a v2 release launch from /games. Test saves, score and challenge separately. | GamePackageManifest, GameDelivery, GameServiceCalls |
| Story | /stories keeps its route, bookmarks, standalone excerpts and protected continuation. | StoryManifestTests, StoryExcerptTests, GameletLaunchStore |
| Poem | /poetry preserves full lines and any shorter, approved excerpt. | NativePublicationTests, NativeEdition |
| Graphic | /graphics keeps only the approved cover publicly available for a paid set. | GameLiveDetails, TitleDelivery, NativePublicationTests |
| Track | /music requires a separate 5–30 second sample shorter than the protected master. | TrackStore, NativeEdition, CreatorDeliveryCheckTests |
| All five | Keep the title and release IDs, deny hidden and offline titles, distinguish team members, guests and buyers. Preserve title-{id:N} for creator products and GUIDs for operator sales. | CreatorMarketPostgresTests.Legacy_artifact_access_follows_the_title_and_its_current_rights, GameAccessTests |
| Manual operation | Features:authoring=false disables nested tools, keeps external uploads, ordinary drafts, rights checks and purchases. No optional provider is required. | Program, InstanceFeatureBehavior, FoundingCatalogBehavior, InstanceSwitchTests |
| Existing grants | No broader remix or sharing rights after upload, retirement, withdrawal or restoration. | RemixGrantPostgresTests, HiddenTitleDeliveryPostgresTests, AdministrationRetirementsTests |
| Mixed package | Publish the two-file Last Ferry fixture only on the local test stack. Test a private desktop launch and a separate anonymous touch session. | test/e2e/specs/stack/multimedia.spec.ts |

## Repeatable checks

From the repository root with the documented test dependencies, use:

```sh
dotnet test backend/Ayrport.slnx --filter 'FullyQualifiedName~Legacy_artifact_access|FullyQualifiedName~InstanceSwitchTests|FullyQualifiedName~GamePackageInspectorTests|FullyQualifiedName~StoryManifestTests|FullyQualifiedName~NativePublicationTests|FullyQualifiedName~CreatorDeliveryCheckTests|FullyQualifiedName~RemixGrantPostgresTests|FullyQualifiedName~HiddenTitleDeliveryPostgresTests'
python3 -I spa/ayrport/public/ayrport-desktop-upload.py --check examples/artifacts/the-last-ferry
test/e2e/run.sh -- multimedia.spec.ts creation-compatibility.spec.ts stories.spec.ts
```

Set AYRPORT_TEST_POSTGRES to the disposable test instance. A skipped database or GPU test is inconclusive. Retain the commit, test counts, build hashes, browser and viewport. Separately test on a real touch device before rollout.

For deployment parity, render the chart with the target overlays, compare effective feature settings and pinned image digests with the installed release, and exercise both master switch states. Record only selected feature flags and versions. Repository values alone cannot confirm live settings.
