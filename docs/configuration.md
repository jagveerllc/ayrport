---
title: Configuration reference
description: "Every Ayrport backend setting: what it accepts, its default, and how the Helm chart and Docker Compose set it."
---

[Shared settings](shared-settings.md) has what every app reads the same way: the app's address, Accounts, the name and look,
links, menus, proxies and request limits. This page has the rest. The web app has no settings of its own: it reads what it
needs from the server (`GET /api/config`). The server checks every setting when it starts, and stops with a message that
names the key when one is wrong.

[Google Analytics](shared-settings.md#google-analytics) is optional and off by default. Set `Analytics:*` only
on the API. The [self-hosting guide](self-hosting.md#google-analytics) lists the events.

- [How settings are supplied](#how-settings-are-supplied)
- [What people can do here](#what-people-can-do-here)
- [Private media](#private-media)
- [Optional Studio suggestions](#optional-studio-suggestions)
- [Delegating featured titles](#delegating-featured-titles)
- [Founding catalog](#founding-catalog)
- [Database](#database)
- [Storage and processing](#storage-and-processing)
- [Retention](#retention)
- [Stories](#stories)
- [Game projects](#game-projects)
- [Game delivery](#game-delivery)
  - [Shared libraries](#shared-libraries)
- [Health endpoints](#health-endpoints)
- [Frontend container](#frontend-container)
- [Helm Secret keys](#helm-secret-keys)

## How settings are supplied

| Where | How keys are written | Notes |
|---|---|---|
| Environment variables | `Accounts__Issuer` (`:` becomes `__`) | What docker compose and the Helm chart use |
| `/app/config/appsettings.extra.json` | Normal JSON (`{"Accounts": {"Issuer": "…"}}`) | Optional. Loaded **after** environment variables, so a key set here wins over the same key in the environment. The Helm chart renders `config.extraAppSettings` and `config.catalog.labels` into it |
| `appsettings.json` in the image | | Defaults only; don't edit |

Lists are indexed: `Catalog__EnabledKinds__0`, `Catalog__EnabledKinds__1`.
ASP.NET Core merges lists from different sources by index, so a shorter list in
a later source does not remove trailing items from an earlier one. Put a whole
list in one place.

Columns used below:

- **Env var**: the environment variable.
- **Helm**: the chart value (under `config` unless noted). Secret values are
  read from the Secret named by `secrets.existingSecret`, or from the
  `secrets.*` value when the chart creates the Secret.
- **Compose**: the variable in `.env` that `compose.yaml` passes through.

Settings marked **secret** should never be put in a ConfigMap or committed.

Several settings exist for a local machine only and are refused outside
`ASPNETCORE_ENVIRONMENT=Development`: local storage and the local processor, and plain HTTP
game origins. docker compose runs the backend
in Development for that reason; the Helm chart runs it in Production and
rejects those values before anything is deployed. A refused startup exits with
code 1 after one line on stderr, `Startup failed: …`, listing every failed
setting.

## What people can do here

[Make an Ayrport your own](customize.md) explains these settings with examples.

| Key | Default | Helm | Notes |
|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` | `config.environment` | See above. Compose sets `Development`, which also shows detailed error pages |
| `Catalog:EnabledKinds` | `[game, story]` | `config.catalog.enabledKinds` | The kinds of title creators can make and players can find: `game`, `story`, `poem`, `image` and `track` ([Studio formats](native-studio.md)) |
| `Catalog:Labels:<kind>` | none | `config.catalog.labels` | What sorts the titles of a kind: its types of label and their values ([Labels](labels.md)). A list, so it belongs in `appsettings.extra.json`, where the chart puts it |
| `Features:<name>` | `true` | `config.features.*` | Set one to `false` to turn a part off (below) |
| `Commerce:CreatorSales` | `false` | `config.commerce.creatorSales` | [Selling titles and taking tips in Studio](creator-marketplace.md) with the creator marketplace in Accounts. Needs the key below |
| `Commerce:DeliveryCheckKey` | none | `secrets.deliveryCheckKey` | 32 to 256 characters without spaces that Accounts sends to ask whether a title can be delivered before it takes a payment ([operator setup](creator-marketplace.md#operator-setup)). A secret, the same as `Marketplace:DeliveryChecks:<product>:Secret` in Accounts. Needed with `Commerce:CreatorSales` |
| `Commerce:Resources:<title ID>` | | `config.commerce.resources` | A title that needs a purchase, and the name of its resource in Accounts ([paid titles and passes](customize.md#paid-titles-and-passes)) |
| `Operator:Subjects` | none | `config.operator.subjects` | [Operators](workspaces.md#operators), by their `sub` in Accounts: they open hidden titles and those for sale, run game jams and choose the titles on the first page |
| `Administration:Enabled` | `false` | `config.administration.enabled` | Move selection of featured games and stories to [Administration](#delegating-featured-titles) instead of operators in the app |
| `Administration:JamsEnabled` | `false` | `config.administration.jamsEnabled` | Move jam management there too, while delegation is enabled and the founding catalog is off |
| `Administration:Subjects` | none | `config.administration.subjects` | Exact Accounts subject IDs allowed to act through Administration |
| `FoundingCatalog:Enabled` | `false` | `config.foundingCatalog.enabled` | Restrict serving and publishing for a [curated release](#founding-catalog) |
| `FoundingCatalog:WorkspaceIds` | none | `config.foundingCatalog.workspaceIds` | Exact workspace IDs whose titles may be served |
| `FoundingCatalog:PublisherSubjects` | none | `config.foundingCatalog.publisherSubjects` | Exact Accounts subject IDs allowed to publish |
| `FoundingCatalog:AutomationIds` | none | `config.foundingCatalog.automationIds` | Allowed API key and assistant connection IDs |
| `Administration:SigningKey` | none | `config.administration.existingSecret` | Name of a Kubernetes Secret containing the key `administration-signing-key`. Its value is the same base64 text as the per-instance signing key in Administration |
| `Assistants:FileHosts` | `[oaiusercontent.com]` | `config.assistants.fileHosts` | The hosts, with everything below them, where [chatbots keep the files of a chat](agents.md#files-from-a-chat). Ayrport fetches files that an assistant passes on from there only. The default is ChatGPT's |
| `Logging:LogLevel:*` | `Information` | `config.extraAppSettings.Logging` | Standard ASP.NET Core logging |

| Feature | What turning it off does |
|---|---|
| `publicAccess` | Only people signed in can browse, search, open pages and play. Everyone else is asked to sign in |
| `discovery` | No catalog, Home, Explore, search or collections. Titles open by their address |
| `delivery` | Nothing can be opened or played, nothing is listed, and comments are closed. People can still delete theirs |
| `publishing` | No new titles, uploads, comments or shared collections, and no changes to what players see. Taking a title offline still works |
| `processing` | No package, image or music uploads, so only poems can be made |
| `authoring` | Studio takes what people made elsewhere, and has none of [its own tools to make it](native-studio.md): no starting points, writing tools, game projects, artwork and sound, remixes or suggestions, whatever their own settings say. People still write poems and stories, upload files, save drafts, publish and sell |

`apiKeys`, `mcp` and `connectors` are in [Shared settings](shared-settings.md#features).

The menu's page names, for `Navigation:LandingPage`, `Order` and `Hidden`, are `games`, `stories`, `explore`, `studio`,
`poetry`, `graphics`, `music`, `collections`, `works` (Discover), `home` and `notifications` (the bell). The previous `images` key still selects the Graphics
page in all three menu settings. Use `graphics` in new configurations.

A workspace's limits come with its plan in
Accounts, and Ayrport counts what they limit itself ([workspaces](workspaces.md#limits)).

## Community remixes

New offers and copies default off. Set `Remixes:Enabled` on the API,
`STUDIO_REMIXES_ENABLED=true` with Compose or `config.remixes.enabled: true` in Helm.
This pilot also needs delivery, discovery, publishing and the relevant catalog kind.
For editable games enable [game projects](#game-projects) and isolated delivery.
No provider or new billing plan is required.

Before enabling offers, review the [permission terms](native-studio.md#make-your-own)
for the installation and test both creator and visitor views using original, cleared material.
Apply migrations first and update all API replicas together. Administration has a new
read-only **Remixes** view under Titles. Refresh its signed manifest and review any changed
pin before relying on it. Roll out the provider and the matching Administration pin
together, even if new offers are off. A mismatched pin blocks delegated reads.
Existing title moderation and appeal actions are unchanged.

The API reconstructs each free game from the immutable project and the pinned kit
at grant review and acceptance. It compares the complete set of served file names
and SHA-256 hashes with the processor inventory. It repeats that check when processing
every new game version of a copy. To check compatibility after changing the kit, run
`node test/creation/kits/build.mjs` and the `RemixGrantPostgresTests` suite. Both
must match the same reviewed fixtures.

For a rights dispute, start from the reported title ID. Find its source and related title
IDs under **Titles → Remixes**. Title reports retain the public credit and source
title and release IDs under the case retention policy, even if a title is later retired. Check the release and credit against the reported material.
Restrict individual titles through the existing case workflow, record the reason and handle
appeals there. Restore a title only after reviewing that title. Hiding a source blocks new
copies without taking down every adaptation. For a broader incident disable remixes and
check all replicas. Withdrawal remains available. Existing drafts, attribution and
restrictions remain in force.

For a launch drill, race a withdrawal with a copy, repeat the same request ID and check for
at most one new draft. Try creating it after losing the destination role, opening it through
an assistant, adding a price and restoring an earlier version. Confirm the required credit
survives. Report one published test title, restrict it, review the appeal and restore it.
Repeat with the pilot disabled. Keep a record of the outcomes without copying draft text.

## Private media

Set `StudioMedia:Enabled` on the API, `STUDIO_MEDIA_ENABLED=true` in Compose or
`config.studioMedia.enabled: true` in Helm. The default is off. Apply migrations before rolling out
the API and web bundle. Manual tools use the existing private storage, database and processing.
Back up the release bucket or local private files and database together. Turning the option off
blocks new library writes. Retained files are still available to authorized editors through the API
for retrieval and deletion. Titles already built remain readable. The optional actions `layout` and `notes`
require both this option and the [suggestion controls](#optional-studio-suggestions).

### Image generation

This requires a trusted, licensed image gateway. The gateway must honor request IDs exactly once,
enforce the spending limit, apply content and rights checks before and after generation, support
reconciliation by ID and avoid logging bodies. Review provider terms, usage rights and privacy
disclosure before allowing a workspace. Use a dedicated HTTPS endpoint without URL credentials,
query string or redirects. Put the bearer key under `media-api-key` in an existing Kubernetes Secret.
Do not give the key to a processing worker, untrusted render or client.

```yaml
config:
  studioMedia:
    enabled: true
    jobs:
      enabled: true
      endpoint: https://media.example.org/render
      model: approved-image-model
      disclosure: "Replace with the recipient, terms and retention for this model."
      existingSecret: studio-media
      workspaces: ["pilot"]
      maxCostMicros: 50000
      installation: { requests: 20, costMicros: 1000000, concurrent: 2 }
      workspace: { requests: 10, costMicros: 500000, concurrent: 1 }
      person: { requests: 5, costMicros: 250000, concurrent: 1 }
```

For Compose or a standalone API set the corresponding `StudioMedia__Jobs__*` variables only
on the API, including `StudioMedia__Jobs__ApiKey` from a secret. Budgets are in millionths of a
US dollar and reset each UTC day. Set matching project limits at the gateway. These are operator
limits and never bill the creator. Disable jobs on all replicas to suspend new generation.

The gateway accepts a JSON POST with `id`, `operation` (image or edit), `model`, `maxCostMicros`,
`prompt` and, for an edit, `image` and `mask` as base64 PNG. Success requires HTTP 200 and
JSON with the matching `id` and `model`, `safe: true`, actual `costMicros` and base64 `image`.
Use non-interlaced 8-bit RGB or RGBA PNG, at most 4 MiB, with the same dimensions for edits.
Return 422 for an uncharged refusal. Never return a URL. Complete within 90 seconds.
Review results expire within 24 hours. Settled operation records expire after 30 days. The trusted
API clears inputs at dispatch and sweeps abandoned work. A timeout or unknown outcome keeps the
reservation. Reconcile expired unconfirmed `MediaCharges` entries by ID against the provider's
ledger using the [reconciliation procedure](media-reconciliation.md). Unconfirmed spending records
survive until reconciliation. Never resubmit the uncertain request.

### Audio and approved narration

Manual composition, import and recording work without a gateway. Serve `/record.html` over
HTTPS as a top-level page on the web origin. Preserve its narrow microphone permission and
the default denial on the application, game and practice hosts, including at the reverse proxy.
Keep the recording page free of third-party scripts.

Add either or both blocks under `config.studioMedia.jobs` in the preceding example.
The endpoint, Secret, workspace list and all three budgets are shared. The highest per-job
price must fit each budget. To leave images disabled omit the top-level model, disclosure
and price. Disable everything by switching off the individual offers and then the gateway.

```yaml
audio:
  enabled: true
  model: licensed-sounds
  disclosure: "Replace with recipient, terms and retention for sounds."
  maxCostMicros: 50000
voice:
  enabled: true
  model: licensed-narration
  disclosure: "Replace with recipient, terms and retention for speech."
  maxCostMicros: 50000
  voices: ["studio-1"]
  languages: ["en-US"]
```

Only use a gateway that enforces original non-vocal output for `audio` and literal plain-text
narration for `voice`. Allow only licensed synthetic voice IDs. Reject impersonation, cloning,
instructions in the text and copying protected music. Use the same receipt contract with
`licensed: true` and base64 `audio` instead of image data. Speech adds `voice`, `language` and
`pace` (0.5–2) to the request and requires the same voice ID in the receipt. Audio must be
canonical PCM16 WAV, mono or stereo, 16, 22.05, 24, 32, 44.1 or 48 kHz, 0.1–90 seconds and
at most 4 MiB. A hash of the exact paragraph binds a voice take to its transcript. This hash
remains with the private job and the accepted take in the editable draft. Review terms and test with a private workspace before admitting real material.

## Optional Studio suggestions

Studio assistance is off by default. It spends the operator’s provider budget. It does not
use a creator’s subscription, change quotas in Accounts or require a model for manual editing.
Only editors of eligible general-audience titles in explicitly listed workspaces can send
a request. The server checks permission and the saved version again. Drafts, publishing
and existing assistant tools work without a provider.

For Docker Compose see [the optional overlay](../examples/compose.suggestions.yaml).
Set its variables in your deployment environment. Use a trusted OpenAI-compatible
endpoint with structured responses, include the API version in the URL and omit
`/chat/completions`. Set a clear notice naming your provider, what it receives and
how long it retains content. Review the provider’s terms before enabling any action.
For Helm, start with this example in private values and replace the example fields.

```yaml
config:
  suggestions:
    enabled: true
    disclosure: "Example Co handles the brief and selected text. See our provider retention notice."
    workspaces: ["example-workspace-id"]
    actions: [critique, breaks]
    ai: { provider: openai, model: "example-model", baseUrl: "https://models.example.org/v1" }
    existingSecret: studio-provider
    installation: { requests: 10, tokens: 327680, concurrent: 2 }
    workspace: { requests: 5, tokens: 163840, concurrent: 1 }
    person: { requests: 3, tokens: 98304, concurrent: 1 }
```

The chart sets `Suggestions:Enabled`, `Disclosure`, `Workspaces`, `Actions` and the three limit
sections, plus `Ai:Provider` and `Ai:Model`, on the API alone. Use the Secret’s `ai-api-key` key
for Gemini or Anthropic and optionally OpenAI. For Vertex, omit the Secret, use
`ai.projectId` and `ai.location` and grant inference only to the API identity. Do not
forward provider credentials through shared environment files or to processors.
Supported writing actions are `draft`, `rewrite`, `breaks`, `critique`, `excerpt`, `outline`
and `scene`. With game projects enabled, add `starter` to suggest a kit from a brief or
`tune` for scoped changes to a game setting. Restrict the list to approved tasks.

Requests and raw token limits reset each UTC day. A single text request needs room
for 32,768 tokens in each scope. Concurrent limits count live leases across replicas.
Uncertain usage keeps the full reservation. The operator should also cap spend at the
provider, monitor usage warnings and exclude request and response bodies from logs.
The database retains receipts, timing, hashed identifiers and usage for 30 days.
Switch `config.suggestions.enabled` off and roll all API replicas to stop new requests.
For Compose, recreate the backend without the overlay. In an emergency revoke provider
access as well. A request already dispatched may still incur a charge.

## Delegating featured titles

By default, [operators](workspaces.md#operators) choose titles in Ayrport. [Administration](https://github.com/jagveerllc/administration), a separate
service for the people who run an installation, can take that job over. Ayrport works without it. First apply the database
migrations. Then configure both services.

Before deploying a new pair of releases, check out the matching `ayrport` and `administration` sources in sibling
directories. Set `AYRPORT_TEST_POSTGRES` to a disposable PostgreSQL server where the test user can create databases.
From the Ayrport root run `dotnet test test/administration -c Release` with .NET 10. This separate test uses the
Administration client and an in-process Ayrport API to check the reviewed titles manifest, denied access, selection,
retries, stale edits and withdrawal. Neither the production project nor the regular solution needs the other checkout.
The report test posts twice with the same request ID, restricts a title from the Administration test server and
verifies the player can no longer retrieve it once the product acknowledges the decision. It uses simulated
Accounts responses. Give `ADMINISTRATION_TEST_POSTGRES` a separate empty test database for the operator service
or leave it unset to use SQLite. Test real network access and operator sign-in separately.

1. Use a private connection from Administration to the Ayrport backend. Keep `/internal/` out of public proxies.
   The chart adds no public route for it. When using a NetworkPolicy, add the Administration backend's namespace
   and pod selector to `networkPolicy.ingressFrom` and permit the corresponding egress. Protect traffic between services
   with TLS or an encrypted service mesh.
2. Generate at least 32 random bytes for this instance alone. Store the base64 text in each service's secret manager.
   For the Ayrport chart, put that text under `administration-signing-key` in an existing Kubernetes Secret. The chart
   injects the value into the API only. Keep the value out of Helm values, the browser and source control.
3. In Administration, register the backend's private origin and the same `Instance:Id` as Ayrport. Review and pin
   the exact [manifest](contracts.md#the-first-page) bytes for that ID. Compute SHA-256 over the compact UTF-8 file
   without a final newline. For another instance, replace only the `instanceId` value in the fixture first.
   Grant only the actions needed on `titles`. On a private installation, operators must also have access to a
   workspace in that instance.
4. Set the following chart values with your own Secret name and Accounts subject IDs. Wait for all API replicas to
   roll over before relying on the new access rules.

```yaml
config:
  administration:
    enabled: true
    jamsEnabled: false
    subjects: [your-operator-subject]
    existingSecret: ayrport-administration
```

The people in `Operator:Subjects` can't choose titles in Ayrport any more. They still open hidden titles, which
a reviewer needs to look at a report, and run jams. To move jam management too, enable `jamsEnabled` and review the
[expanded manifest](contracts.md#game-jams). Jam browsing, voting and entry stay in Ayrport. Update the pinned digest and
grant only the necessary capabilities. Anyone with `jams.read` can see upcoming themes. Do not enable that grant on a public host.
A mismatched digest blocks all delegated reads and changes. A change to the manifest needs a coordinated rollout.

Both manifests include a read-only [retired creator titles](creator-marketplace.md#reviewing-retired-titles) tab
for everyone with `titles.read`. Review those grants before updating the digest. The tab remains available after
creator sales are disabled. Payment records require separate access in Accounts. When rolling back to an older
provider release, restore its matching manifest digest too.

The API refuses to start with delegation enabled and no subjects or an invalid key. An outage in Administration keeps
the current selections and leaves local editing disabled. To roll back, set `Administration:Enabled` to `false` and
restart every API replica. The controls return for the people in `Operator:Subjects`.

## Founding catalog

Use a curated release when only named publishers should contribute. Set the same policy on the API and processing
workers. A minimal Helm configuration for a single audited workspace follows.

```yaml
config:
  foundingCatalog:
    enabled: true
    workspaceIds: [your-workspace-id]
    publisherSubjects: [your-accounts-subject]
    automationIds: []
```

- List the immutable IDs from Accounts. IDs are case sensitive. An empty list denies the corresponding access.
  An API key or connection also needs its own ID in `automationIds`. Use the dashed API key UUID or the connection
  ID. Never supply the credential. Membership, effective plan, instance, purchase and audience checks still apply.
- Review **all** existing works and pending uploads in a workspace before listing it. The workspace controls which
  existing titles can be served, including public addresses, previews and gamelets. The publisher list controls who
  can make new releases and change public material. Removing a publisher alone leaves that workspace's releases
  available. Withdraw a title or remove the whole workspace to take it offline.
- Guest play remains available where the app allows it. Public and unlisted personal collections need an approved
  publisher. Private collections and saves remain personal. Jams, public comments, scores, shared rooms and bearer
  upload links are disabled. Approved assistants should supply files directly. The private operator manifest contains
  only titles during this release, even if `jamsEnabled` is set.
- Pause writes and drain processor queues before changing the policy or revoking an automation ID. Old uploads
  record the submitting person and workspace without the original automation ID. Restart all API and worker replicas,
  purge cached public responses and verify guest play, withdrawal and denial on an old link. Already downloaded
  files cannot be recalled. Removing an allowlist entry never deletes the underlying data or changes retention.

## Database

The catalog's search uses the `pg_trgm` extension, which comes with PostgreSQL. The first
migration adds it, so the user that runs migrations needs `CREATE` on the database (or an administrator runs
`CREATE EXTENSION pg_trgm` first).

The settings are the [shared ones](shared-settings.md#database), with one difference:

Every process has its own pool of `Database:MaxPoolSize` connections, and each API replica one more that listens for
game rooms and live events. Count both for the replicas that a rollout adds. Compose sets
`DATABASE_MAX_POOL_SIZE` (20).

## Storage and processing

Uploaded ZIPs are untrusted. They are never unpacked by the API: a processor
checks them (paths, sizes, manifest, file counts) and writes a flat, checked
inventory, which trusted code verifies again before it commits a release.
[contracts.md](contracts.md#browser-game-package-and-processing) has the
package rules. Game images take the same path, with the same settings: the
processor decodes them and trusted code checks its WebP output
([media.md](media.md#processing-and-isolation)).

| Key | Default | Env var | Helm | Notes |
|---|---|---|---|---|
| `Storage:Mode` | `disabled` | `Storage__Mode` | `config.storage.mode` (`disabled`, `gcs`) | `disabled` refuses uploads (503) and serves no game files. `local` uses the filesystem under `Storage:Root` in **Development only** (Compose). `gcs` uses private Google Cloud Storage buckets. The API streams files to players. Processor Jobs receive short-lived signed URLs for their input and output. |
| `Storage:Root` | | `Storage__Root` | | `local` only, required there: relative to the content root unless absolute. Compose uses `/app/data` on the `game-data` volume |
| `Storage:UploadBucket` | | `Storage__UploadBucket` | `config.storage.uploadBucket` | `gcs` only, required there. Uploaded ZIPs, and game images before processing (`media/`) |
| `Storage:ReleaseBucket` | | `Storage__ReleaseBucket` | `config.storage.releaseBucket` | `gcs` only, required there. Validated release files (`releases/`), their Brotli copies (`encoded/`), game image renditions (`media/`) and optional [shared libraries](#shared-libraries) (`shared/`) |
| `Processing:Mode` | `disabled` | `Processing__Mode` | `config.processing.mode` (`disabled`, `job`) | `disabled`: uploads refused, and only poems can be made. `local`: a child process with an empty environment on the same machine, **Development only**, with local storage. `job`: one restricted Kubernetes Job per upload, with `gcs` storage |
| `Processing:WorkerEnabled` | `false` | `Processing__WorkerEnabled` | set by the chart (`processingWorker.enabled`) | True only on the trusted processing worker, which creates the Jobs. Needs `Storage:Mode=gcs`, `Processing:Mode=job` and the three settings below. The public API never runs it |
| `Processing:Namespace` | | `Processing__Namespace` | `processor.serviceAccount.namespace` | The processor Jobs' namespace. Never the app's |
| `Processing:Image` | | `Processing__Image` | `processor.image` | The processor image, pinned by digest (the chart refuses a tag) |
| `Processing:InstanceName` | | `Processing__InstanceName` | the release name | The Jobs' `app.kubernetes.io/instance` label, which the chart's processor NetworkPolicy selects |
| `Processing:RuntimeClassName` | empty | `Processing__RuntimeClassName` | `config.processing.runtimeClassName` | Optional Kubernetes RuntimeClass for untrusted processor Jobs. Set e.g. `gvisor` where installed. An empty value uses the cluster default |
| `Processing:JobServiceAccount` | `ayrport-processor` | `Processing__JobServiceAccount` | `processor.serviceAccount.name` (default `<fullname>-processor`) | The Jobs' ServiceAccount: no token, no identity |
| `Processing:StorageAddresses` | empty | `Processing__StorageAddresses__0`, … | `processor.storageAddresses` | The IP addresses at which a Job finds `storage.googleapis.com`. With these it needs no DNS, and the chart's NetworkPolicy lets it reach nothing else. Empty: DNS and public HTTPS |
| `Processing:ProcessorPath` | the packaged processor | `Processing__ProcessorPath` | | `local` only: the processor assembly to run |

## Retention

How long Ayrport keeps builds and uploads that nobody can use. **Every period is empty by default, which keeps
everything: nothing is deleted automatically unless you set a period.** A period is a whole number of days, 1 to 3650;
anything else stops startup.

| Key | Default | Env var | Helm | Removes, once the period has passed |
|---|---|---|---|---|
| `Retention:LapsedPublishingDays` | empty (keep) | `Retention__LapsedPublishingDays` | `config.retention.lapsedPublishingDays` | Every release of the games of a workspace whose publishing right ended. The games, their details and images stay, so restoring the right and uploading again brings them back |
| `Retention:HiddenGamesDays` | empty (keep) | `Retention__HiddenGamesDays` | `config.retention.hiddenGamesDays` | Every release of a title a moderator has hidden, counted from that decision. Showing it again first keeps them. Consider what your moderation and legal obligations need before setting this |
| `Retention:InactiveReleasesDays` | empty (keep) | `Retention__InactiveReleasesDays` | `config.retention.inactiveReleasesDays` | A release other than the active one, counted from when it stopped being active or was created without being activated |
| `Retention:OrphanedUploadsDays` | empty (keep) | `Retention__OrphanedUploadsDays` | `config.retention.orphanedUploadsDays` | Abandoned package and image uploads still waiting or processing after the period. Recent processing, release references, live images and existing renditions prevent expiry. Expired uploads fail (`upload-expired`). The GCS sweep also removes old, untracked temporary objects by exact key and generation. Leave age-only bucket expiry disabled so active jobs keep their sources |

- **Notice.** A period counts from the later of when something entered its state and when the period was first set
  (Ayrport records that). So setting a period, or shortening one, never removes anything without the whole period's
  notice: the studio shows the game's editors the date its builds, or an inactive release, will be removed, and
  they can download each release as a ZIP until then. Clearing a period and setting it again starts afresh.
- **The worker.** API replicas run an hourly retention pass, one at a time. Processing workers skip this pass. It
  records each workspace's standing, marks what is due, and then deletes it from storage first and its file and
  image rows after; the game, its upload history and players' saves stay. Every step can run again
  safely. Each pass logs one line with its counts (`Retention pass in … ms: …`).
- **Lapses.** A lapse counts from the right's past paid-through time when it is known, else from when a pass first
  saw it ended. A right restored before the date stops the clock; a later paid-through time on a lapsed right (a
  renewal between two passes that has ended again) starts a new period from it.
- **Fail closed.** A lapsed workspace's builds go only if the pass has just confirmed the right is still ended; when
  Accounts can't be reached, nothing is removed.
- **Deleted workspaces** wait for no period. Their titles are erased within minutes
  ([a deleted workspace](workspaces.md#a-deleted-workspace)).

## Stories

[Stories](story-publications.md) are off until you turn them on, one part at a time if you like. Running the API
directly with the Development settings turns all four on. Restart every API replica to change them. An unknown key
under `Stories` stops startup. The usual plan, role, moderation and storage checks still apply.

| Key | Default | Env var | Helm | Compose | Effect |
|---|---|---|---|---|---|
| `Stories:Uploads` | false | `Stories__Uploads` | `config.stories.uploads` | `STORIES_UPLOADS` | Story creation, editing, uploads and publication |
| `Stories:Reading` | false | `Stories__Reading` | `config.stories.reading` | `STORIES_READING` | Detail pages, media, launches and editor previews |
| `Stories:Discovery` | false | `Stories__Discovery` | `config.stories.discovery` | `STORIES_DISCOVERY` | Combined Home, story catalog, Continue shelf and story feed visibility |
| `Stories:Excerpts` | false | `Stories__Excerpts` | `config.stories.excerpts` | `STORIES_EXCERPTS` | Sample management and launches |
| `Stories:DisableWarmup` | false | `Stories__DisableWarmup` | `config.stories.disableWarmup` | `STORIES_DISABLE_WARMUP` | Stop speculative cover and package downloads of games and stories in new Explore results |

`Discovery` decides only what is listed. A public story still opens by its address while `Reading` is on.

## Game projects

`Projects:Enabled` is off by default. Set `STUDIO_PROJECTS_ENABLED=true` in Compose or
`config.projects.enabled: true` in the Helm chart for the game designer. Enable the game
kind too. To use quick play, enable game delivery and route
`practice.<GameDelivery:RootDomain>` to the API. The existing wildcard DNS, certificate,
ingress and frame policy cover it. Keep this domain separate from application sessions,
preferably on a separate registrable domain. Never use a shared parent-domain cookie.
Use HTTPS except for development on localhost. The configured app origin is the only
permitted embedding origin. No additional storage, keys or model account are needed.

The practice host offers a single built-in page per kit version and byte digest.
It rejects other requests, including app routes and service worker registrations.
The editor checks its own digest before sending project data to the frame. Roll out
matching backend and frontend images together. During a mismatch, reloading after
rollout restores practice. Keep older kit bytes unchanged when adding a new kit.
Turning off projects prevents new practice sessions. Previously built games use
their own copies of the runtime. See [Design a game](native-studio.md#design-a-game).

Remix approval checks the complete playable package against the reviewed runtime and launcher.
If you tested a prerelease kit before these files were finalized, rebuild from its private source,
review the new version and publish it before offering it for remix. Existing releases keep their
original files. See the [kit compatibility checks](../test/creation/kits/README.md).

## Game delivery

Each launch gets its own browser origin,
`{Scheme}://g-l<launch id>.{RootDomain}[:{Port}]`, served by the backend and
framed only by `AppOrigin`. On those hosts the backend serves only the
validated files of the launched release, refuses `/api`, `/mcp`, OAuth discovery and `/health`, and
refuses service workers.

| Key | Default | Env var | Helm | Compose | Notes |
|---|---|---|---|---|---|
| `GameDelivery:Enabled` | `false` | `GameDelivery__Enabled` | `gameContent.enabled` | fixed `true` | Off: launches answer 503 |
| `GameDelivery:RootDomain` | | `GameDelivery__RootDomain` | `gameContent.rootDomain` | `GAME_ROOT_DOMAIN` (`games.ayrport.localhost`) | Required when enabled. A DNS name of its own, e.g. `games.example.com`: needs wildcard DNS and a wildcard TLS certificate. In production, prefer a registrable domain other than the app's (startup logs a warning when they share one; see [self-hosting](self-hosting.md#game-delivery)) |
| `GameDelivery:Scheme` | `https` | `GameDelivery__Scheme` | `gameContent.scheme` | fixed `http` | `http` only in Development |
| `GameDelivery:Port` | | `GameDelivery__Port` | `gameContent.port` | `HTTP_PORT` | The public port of game origins when it isn't the scheme's default. 1 to 65535 |
| `GameDelivery:AppOrigin` | | `GameDelivery__AppOrigin` | `gameContent.appOrigin` (default: `config.publicUrl`'s origin) | `http://${APP_HOST}:${HTTP_PORT}` | Required when enabled: exactly the app's origin (no path), the only allowed frame ancestor. HTTPS outside Development. The app's host must not be `RootDomain` or under it |
| `GameDelivery:SharedLibraries` | `[]` | `GameDelivery__SharedLibraries__0__Name`, `…__Kind`, `…__Sha256` | `gameContent.sharedLibraries` | | Public files approved for browser caching across launches. Each entry identifies one exact build. |
| `GameDelivery:RedirectSharedLibraries` | `true` | `GameDelivery__RedirectSharedLibraries` | `gameContent.redirectSharedLibraries` | | Redirect eligible requests and create verified shared copies on demand. Has no effect with an empty list. |

### Shared libraries

**Only approve code you can redistribute publicly.** Anyone can download a shared file once
Ayrport has verified it, even if its first use came from a private game. Choose a trusted
export and run `sha256sum index.wasm index.js` on the uncompressed files. Verify the source,
license and required notices before adding a digest. Keep game-specific code and assets private.

For example, these Helm values match the WebAssembly runtime and JavaScript loader from
Godot 4.7.2's single-threaded Web release template. Check your own files before using them.

```yaml
gameContent:
  enabled: true
  rootDomain: games.example.com
  redirectSharedLibraries: false  # Set to true after all replicas have the list.
  sharedLibraries:
    - name: godot-4.7.2-runtime
      kind: wasm
      sha256: fc74679e3b97f76878947fcd4fbe1268cbfa6188182a2e33bbc3f5dc9bfa57d0
    - name: godot-4.7.2-loader
      kind: javascript
      sha256: 33c94cb3175f3333b82e2a3be5e8e86f77986f0aa2042b1631f6367a4e5bb6ba
```

Add an entry for each distinct version or build you want browsers to reuse. Supply the whole
list in one place. The chart requires game delivery and rejects a second list in
`config.extraAppSettings` when `gameContent.sharedLibraries` is populated.

| Backend key | Helm field | Value |
|---|---|---|
| `Name` | `name` | Unique label ignoring case, 1–128 printable characters, no leading or trailing whitespace |
| `Kind` | `kind` | `wasm` for a `.wasm` file or `javascript` for a self-contained `.js` or `.mjs` file |
| `Sha256` | `sha256` | Unique SHA-256 of the file, 64 lowercase hexadecimal digits |

The web app fetches the first entry of each kind as soon as somebody arrives, at low priority and at most once a day,
so that the first game finds its engine in the browser's cache. Browsers that save data or have a slow connection skip
this. Put the build that most of your games use first.

1. Check that the [game wildcard](self-hosting.md#game-delivery) routes `shared.<RootDomain>`
   to the API. Deploy the list to every replica with redirects disabled. This prepares the
   public route and game content policy while keeping requests on each game's origin.
2. Once every replica has the list, enable redirects. Sessions opened before the policy
   changed may need a reload. On first authorized use the API verifies the file and stores
   a copy at `shared/sha256/<digest>` under `Storage:Root` or in the private release bucket.
   A smaller Brotli copy can sit alongside it with a `.br` suffix. The uncompressed file limit
   is 64 MiB. If the API cannot prepare a copy it serves the game file normally.
3. Launch two matching games with browser caching enabled and check the Network panel. The
   [game host](contracts.md#game-host-and-bridge) checks access each time, then redirects
   eligible requests to the same public URL. Cache eviction, private browsing or separate
   cache partitions can cause a repeat download.

To retire a version, first disable redirects on every replica, then remove the entry.
Disabling redirects alone keeps previously shared files public. Release cleanup leaves
shared copies in place. Once the entry is gone from all replicas, you can delete its stored
copies. Browsers can keep a public response cached for a year.

## Health endpoints

The backend serves `/health/live` (the process is up, without touching the
database) and `/health/ready` (the database answers). API readiness also waits for the initial load of deleted subjects.
The processing worker exposes only these probe routes. The frontend's nginx serves `/health`.
None of them is routed by the chart's Ingress or HTTPRoute; probes reach the
pods directly. The web app answers 404 for `/health/*`.

## Frontend container

Preserve `Host` including its port at the edge and overwrite `X-Forwarded-Proto` with the original
`https` or `http` scheme. The app ignores `X-Forwarded-Host`. HTTPS responses from the frontend
and the non-development API set one year of HSTS including subdomains. The frontend uses
`Cross-Origin-Opener-Policy: same-origin-allow-popups` to support sign-in windows.

The nginx image serves the SPA with a strict Content-Security-Policy
(`script-src 'self'`, no inline scripts) and proxies to the backend when asked.

| Env var | Helm | Notes |
|---|---|---|
| `API_UPSTREAM` | `frontend.apiUpstream` (derived) | Backend URL for `/api/`, `/mcp` and OAuth discovery. Empty disables the proxy |
| `PAGE_HEAD_UPSTREAM` | the backend, or `frontend.apiUpstream` | Backend URL that nginx asks for [public metadata and title previews](contracts.md#public-pages), `/robots.txt` and `/sitemap.xml`. An empty value uses `API_UPSTREAM`. [Check the route](self-hosting.md#check-public-pages) |
| `CSP_CONNECT_SRC` | derived, plus `frontend.csp.connectSrc` | The origin of `Accounts:Issuer`, where people sign in |
| `CSP_GAME_SRC` | derived from `gameContent` | The game origins, `https://*.games.example.com`: the app frames games and fetches [shared libraries](#shared-libraries) there |
| `CSP_FRAME_SRC` | `frontend.csp.frameSrc` | Other origins to frame; usually empty |
| `CSP_SCRIPT_SRC` | `frontend.csp.scriptSrc` | Extra script sources; usually empty |
| `INSTANCE_NAME`, `INSTANCE_DESCRIPTION` | from `config.instance` | Page title and description before the app starts. The chart uses `config.branding.tagline` when there is no description |
| `INSTANCE_FAVICON`, `INSTANCE_SOCIAL_IMAGE` | from `config.branding` | Paths on the app's address. The social image also needs `INSTANCE_ORIGIN` |
| `INSTANCE_ORIGIN` | from `config.publicUrl` | The app's HTTPS origin, for absolute links in previews |
| `GAME_DELIVERY_ROOT_DOMAIN` | (not set) | In Compose, nginx forwards `g-l<launch id>.<root>` and `shared.<root>` to `API_UPSTREAM` on the app's public port. In Kubernetes the Ingress or HTTPRoute routes both hosts |

The frontend proxy allows 257 MiB for ZIP uploads under `/api` and `/mcp` and for files sent with an
[upload link](contracts.md#upload-links), 97 MiB for recordings, 17 MiB for media forms and 4 MiB for MCP messages. An ingress in front needs at least
the same (`proxy-body-size: 257m` for ingress-nginx) and WebSocket support for
the game services.

## Helm Secret keys

The chart reads these keys from `secrets.existingSecret`, or creates a Secret
with them from `secrets.*`:

| Key | Value | Required |
|---|---|---|
| `database-password` | `secrets.databasePassword`, generated once for the bundled PostgreSQL | with a database of your own, unless `externalDatabase.existingSecret` (with `passwordKey`) holds it |
| `accounts-client-secret` | `secrets.accountsClientSecret` | always: the secret of the client `<instance>-service` in Accounts |

A missing required key leaves pods in `CreateContainerConfigError`. The
migration Job gets a hook-scoped copy of the database password only.
