---
title: Configuration reference
description: "Every Ayrport backend setting: what it accepts, its default, and how the Helm chart and Docker Compose set it."
---

[Shared settings](shared-settings.md) has what every app reads the same way: the app's address, Accounts, the name and look,
links, menus, proxies and request limits. This page has the rest. The web app has no settings of its own: it reads what it
needs from the server (`GET /api/config`). The server checks every setting when it starts, and may reject startup or withhold an unavailable capability.

[Google Analytics](shared-settings.md#google-analytics) is optional and off by default. Set `Analytics:*` only
on the API. The [self-hosting guide](self-hosting.md#google-analytics) lists the events.

- [How settings are supplied](#how-settings-are-supplied)
- [What people can do here](#what-people-can-do-here)
- [Private media](#private-media)
- [AI in Studio](#ai-in-studio)
- [Delegating featured titles](#delegating-featured-titles)
- [Founding catalog](#founding-catalog)
- [Database](#database)
- [Storage and processing](#storage-and-processing)
- [Retention](#retention)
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

Lists are indexed: `Operator__Subjects__0`, `Operator__Subjects__1`.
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
| `Catalog:Labels` | none | `config.catalog.labels` | What sorts the titles: the types of label and their values ([Labels](labels.md)). A list, so it belongs in `appsettings.extra.json`, where the chart puts it |
| `Features:<name>` | `true` | `config.features.*` | Set one to `false` to turn a part off (below) |
| `Commerce:CreatorSales` | `false` | `config.commerce.creatorSales` | [Selling titles and taking tips in Studio](creator-marketplace.md) with the creator marketplace in Accounts. Needs the key below |
| `Commerce:DeliveryCheckKey` | none | `secrets.deliveryCheckKey` | 32 to 256 characters without spaces that Accounts sends to ask whether a title can be delivered before it takes a payment ([operator setup](creator-marketplace.md#operator-setup)). A secret, the same as `Marketplace:DeliveryChecks:<product>:Secret` in Accounts. Needed with `Commerce:CreatorSales` |
| `Commerce:Resources:<title ID>` | | `config.commerce.resources` | A title that needs a purchase, and the name of its resource in Accounts ([paid titles and passes](customize.md#paid-titles-and-passes)) |
| `Operator:Subjects` | none | `config.operator.subjects` | [Operators](workspaces.md#operators), by their `sub` in Accounts: they open hidden titles and those for sale, run game jams and choose the titles on the first page |
| `Administration:Enabled` | `false` | `config.administration.enabled` | Move selection of featured titles to [Administration](#delegating-featured-titles) instead of operators in the app |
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
| `discovery` | No catalog, Explore, search or collections. Titles open by their address |
| `delivery` | Nothing can be opened or played, nothing is listed, and comments are closed. People can still delete theirs |
| `publishing` | No new titles, uploads, comments or shared collections, and no changes to what players see. Taking a title offline still works |
| `processing` | No uploads are checked, so there are no new versions, and no tests in Studio |
| `authoring` | Turns off private projects, optional media, the [AI model in Studio](#ai-in-studio) and community remixes, whatever their own settings say. Publishing an uploaded file still requires processing and publishing |

`apiKeys`, `mcp` and `connectors` are in [Shared settings](shared-settings.md#features).

Use `artifacts` as the public destination. `games` and `works` redirect to the same catalog.
Other destinations include `explore`, `collections` and `studio`. Do not configure a menu
per category. Use links such as `/artifacts?category=story` for filtered views.

A workspace's limits come with its plan in
Accounts, and Ayrport counts what they limit itself ([workspaces](workspaces.md#limits)).

## Community remixes

New offers and copies default off. Set `Remixes:Enabled` on the API,
`STUDIO_REMIXES_ENABLED=true` with Compose or `config.remixes.enabled: true` in Helm.
This pilot also needs delivery, discovery, and publishing.
For editable games enable [game projects](#game-projects) and isolated delivery.
No provider or new billing plan is required.

Before enabling offers, review the [permission terms](native-studio.md#make-your-own)
for the installation and test both creator and visitor views using original, cleared material.
Apply migrations first and update all API replicas together. Administration has a new
read-only **Remixes** view under Titles. Refresh its signed manifest and review any changed
pin before relying on it. Roll out the provider and the matching Administration pin
together, even if new offers are off. A mismatched pin blocks delegated reads.
Existing title moderation and appeal actions are unchanged.

Only a general-audience, free public version can be offered whose files are all text, but for its cover, and that
keeps no source of its own. The API checks every file of it. Acceptance binds the exact release,
components and credit. The terms allow an editable copy and free publication on this
installation. They prohibit sale, tips, onward grants, redistribution off site and
transfer to AI tools. Withdrawal stops new copies. Existing restrictions remain.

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

Manual project assets use the ordinary private draft store. To enable optional media
requests, set `StudioMedia:Enabled` and `StudioMedia:Jobs:Enabled` on the API. Use the
[media profile](../charts/ayrport/examples/authoring/media.yaml) or the development overlay
`deploy/compose.media.yaml`. Set the [daily spending limits](#daily-spending-limits) and
the narrower per-media limits below. Verify the profile without granting any builder
access to a media gateway. Back up private files and the database together.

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
JSON with the matching `id` and `model`, `safe: true`, `licensed: true`, actual `costMicros` and base64 `image`.
Use non-interlaced 8-bit RGB or RGBA PNG, at most 4 MiB, with the same dimensions for edits.
Return 422 for an uncharged refusal. Never return a URL. Complete within 90 seconds.
Review results expire within 24 hours. Settled operation records expire after 30 days. The trusted
API clears inputs at dispatch and sweeps abandoned work. A timeout or unknown outcome keeps the
reservation. Reconcile expired unconfirmed `MediaCharges` entries by ID against the provider's
ledger using the [reconciliation procedure](media-reconciliation.md). Unconfirmed spending records
survive until reconciliation. Never resubmit the uncertain request.

### Audio and approved narration

An artifact can always include local audio the creator is entitled to use.
Generated audio and speech each require their own model, price and consent.
For voice, use one unchanged line from a saved `.txt` or `.md` file.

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
at most 4 MiB. A hash of the exact line binds a voice job to the saved transcript. Review terms and test with a private workspace before admitting real material.

### Daily spending limits

Media jobs are paid by the operator. Set **all three** daily ceilings, in millionths of a US dollar. While one is missing or
zero, no job runs, and the most that one job may cost has to fit each of them. For example, these Helm values spend at most
one dollar a day on the whole installation and twenty-five cents on one person.

```yaml
config:
  providerBudget:
    installationMicros: 1000000
    workspaceMicros: 500000
    personMicros: 250000
```

The API's settings are `ProviderBudget:InstallationMicros`, `ProviderBudget:WorkspaceMicros` and `ProviderBudget:PersonMicros`.
Keep them the same on all replicas. The log warns at 80 percent. A failed job may have cost money already, so
[check the receipt](media-reconciliation.md) before you give what was held for it back to the budget.

## AI in Studio

With an AI model, people make and change titles in their own words ([in Studio](native-studio.md#make-it-with-an-ai-model), [in the API](artifact-api.md#ask-the-ai-model)). It is off until
`Ai:Provider` names a provider. [Shared settings](shared-settings.md#ai) has the provider, its key and the models that people can
choose. [Generated media](#private-media) has settings of its own.

| Setting | Default | Helm | Meaning |
| --- | --- | --- | --- |
| `Ai:TokenPricePerMillionUsd` | none | `config.ai.tokenPricePerMillionUsd` | What a million `ai_tokens` cost in Accounts' catalog, in US dollars. Studio says with it what a request will cost before somebody sends it. Needed with a provider. With `0` it names no price |
| `Ai:MaxModelCallsPerWorkspacePerDay` | `500` | `config.ai.maxModelCallsPerWorkspacePerDay` | How often a workspace may ask the model in a day (UTC), at most 1,000,000. A request takes one to four of these with its repairs, seldom more. Those that end without an answer count too, although the workspace doesn't pay for them. `0` is no limit, and a workspace with unlimited usage has none |

What people ask for is paid from [usage in Accounts](workspaces.md#ai-usage). Two things have to be in Accounts' catalog first:

1. The feature `ai` on every tier of Ayrport that may use it. Without it, asking answers 402 `feature-not-included`.
2. The meter `ayrport.ai_tokens` with its price, the one of `Ai:TokenPricePerMillionUsd`. It adds nothing to what a plan includes: requests use up what the workspace
   has already. When that is gone, a request ends with `usage-limit`. Without the meter, it ends with `usage-rejected`.

**Results are played before people get them** where [builders](#game-projects) are configured that have an image for the recipe `play-v1`. They play one work at a time, for half a minute to two minutes, so
plan for as many as people will ask at once. One person has one of them at a time, and 20 minutes of playing within an hour. While none is free, a result waits for three minutes
and is then only checked as a file. Without builders, that is all, and Studio says so.

A request goes on after its page is closed, in the API's own process. When that restarts, the request ends with `interrupted`, and what was held for it goes back.

AI in Studio needs [`Projects:Enabled`](#game-projects), because it reads a private project. To turn it off, set `Ai:Provider` to `none`.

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

Uploaded `.ayr` files are untrusted. The API never unpacks them: a processor
checks them against the format's rules and writes a flat, checked
inventory, which trusted code verifies again before it commits a version.
[contracts.md](contracts.md#ayr-files-and-their-check) says
how. Pictures take the same path, with the same settings: the
processor decodes them and trusted code checks its WebP output
([media.md](media.md#processing-and-isolation)).

| Key | Default | Env var | Helm | Notes |
|---|---|---|---|---|
| `Storage:Mode` | `disabled` | `Storage__Mode` | `config.storage.mode` (`disabled`, `gcs`) | `disabled` refuses uploads (503) and serves no files of titles. `local` uses the filesystem under `Storage:Root` in **Development only** (Compose). `gcs` uses private Google Cloud Storage buckets. The API streams files to players. Processor Jobs receive short-lived signed URLs for their input and output. |
| `Storage:Root` | | `Storage__Root` | | `local` only, required there: relative to the content root unless absolute. Compose uses `/app/data` on the `work-data` volume |
| `Storage:UploadBucket` | | `Storage__UploadBucket` | `config.storage.uploadBucket` | `gcs` only, required there. Uploaded `.ayr` files, and pictures before processing (`media/`) |
| `Storage:ReleaseBucket` | | `Storage__ReleaseBucket` | `config.storage.releaseBucket` | `gcs` only, required there. The checked files of every version (`releases/`), their Brotli copies (`encoded/`), pictures (`media/`) and optional [shared libraries](#shared-libraries) (`shared/`) |
| `Processing:Mode` | `disabled` | `Processing__Mode` | `config.processing.mode` (`disabled`, `job`) | `disabled`: uploads refused, no new releases. `local`: a child process with an empty environment on the same machine, **Development only**, with local storage. `job`: one restricted Kubernetes Job per upload, with `gcs` storage |
| `Processing:UploadsPerMinute` | `5` | `Processing__UploadsPerMinute` | `config.processing.uploadsPerMinute` | How many `.ayr` files one person or key may upload in a minute, 1 to 600. The parts of a large file count as one. Each file takes a processor for some seconds, so raise it for a while to fill a catalog |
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
| `Retention:HiddenWorksDays` | empty (keep) | `Retention__HiddenWorksDays` | `config.retention.hiddenWorksDays` | Every release of a title a moderator has hidden, counted from that decision. Showing it again first keeps them. Consider what your moderation and legal obligations need before setting this |
| `Retention:InactiveReleasesDays` | empty (keep) | `Retention__InactiveReleasesDays` | `config.retention.inactiveReleasesDays` | A release other than the active one, counted from when it stopped being active or was created without being activated |
| `Retention:OrphanedUploadsDays` | empty (keep) | `Retention__OrphanedUploadsDays` | `config.retention.orphanedUploadsDays` | Abandoned uploads of files and pictures still waiting or processing after the period. Recent processing, release references, live images and existing renditions prevent expiry. Expired uploads fail (`upload-expired`). The GCS sweep also removes old, untracked temporary objects by exact key and generation. Leave age-only bucket expiry disabled so active jobs keep their sources |

- **Notice.** A period counts from the later of when something entered its state and when the period was first set
  (Ayrport records that). So setting a period, or shortening one, never removes anything without the whole period's
  notice: the studio shows the game's editors the date its builds, or an inactive release, will be removed, and
  they can download each version until then. Clearing a period and setting it again starts afresh.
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

## Game projects

Set `Projects:Enabled=true` on the API for [editable projects](native-studio.md). Helm uses
`config.projects.enabled`.
Local Compose enables `STUDIO_PROJECTS_ENABLED` by default. Keep authoring, publishing,
processing and delivery enabled. Check `settings.artifactStudioEnabled` in `GET /api/config`
and try a private draft as an editor. A successful capability check does not grant workspace access.

The [manual profile](../charts/ayrport/examples/authoring/manual.yaml) uses the normal database,
storage, processor and wildcard delivery domain. No model or separate build service is needed.
Private tests use a fresh `t-…` host and expire after 15 minutes. Isolate every origin from
application cookies. Permit embedding only by the app. Use HTTPS outside local development.

To build managed Web and Godot projects, configure `ArtifactBuilds:Gateway` and the dedicated
`ArtifactBuilds:Token` for a [private build gateway](../deploy/artifact-builds/README.md).
Helm uses `config.artifactBuilds.enabled`, `gateway` and `existingSecret` with key
`artifact-build-token`. Follow the [build profile](../charts/ayrport/examples/authoring/builds.yaml).
Install the isolated workers separately and validate resource limits, network denial,
credential isolation, expiry and output inspection before connecting the API. For local
development use the Compose overlay `deploy/compose.builds.yaml`. Keep builder tokens,
cluster credentials and container sockets out of project jobs. With builders off, creators
can still download the source and upload a finished `.ayr` file.

## Game delivery

Each launch gets its own browser origin,
`{Scheme}://g-l<launch id>.{RootDomain}[:{Port}]`, served by the backend and
framed only by `AppOrigin`. On those hosts the backend serves only the
validated files of the launched release, refuses `/api`, `/mcp`, OAuth discovery and `/health`, and
refuses service workers other than Ayrport's own.

| Key | Default | Env var | Helm | Compose | Notes |
|---|---|---|---|---|---|
| `WorkDelivery:Enabled` | `false` | `WorkDelivery__Enabled` | `workContent.enabled` | fixed `true` | Off: launches answer 503 |
| `Explore:DisableWarmup` | `false` | `Explore__DisableWarmup` | | | Disable prefetch for upcoming Explore previews. |
| `WorkDelivery:RootDomain` | | `WorkDelivery__RootDomain` | `workContent.rootDomain` | `WORK_ROOT_DOMAIN` (`games.ayrport.localhost`) | Required when enabled. A DNS name of its own, e.g. `games.example.com`: needs wildcard DNS and a wildcard TLS certificate. In production, prefer a registrable domain other than the app's (startup logs a warning when they share one; see [self-hosting](self-hosting.md#game-delivery)) |
| `WorkDelivery:Scheme` | `https` | `WorkDelivery__Scheme` | `workContent.scheme` | fixed `http` | `http` only in Development |
| `WorkDelivery:Port` | | `WorkDelivery__Port` | `workContent.port` | `HTTP_PORT` | The public port of game origins when it isn't the scheme's default. 1 to 65535 |
| `WorkDelivery:AppOrigin` | | `WorkDelivery__AppOrigin` | `workContent.appOrigin` (default: `config.publicUrl`'s origin) | `http://${APP_HOST}:${HTTP_PORT}` | Required when enabled: exactly the app's origin (no path), the only allowed frame ancestor. HTTPS outside Development. The app's host must not be `RootDomain` or under it |
| `WorkDelivery:SharedLibraries` | `[]` | `WorkDelivery__SharedLibraries__0__Name`, `…__Kind`, `…__Sha256` | `workContent.sharedLibraries` | | Public files approved for browser caching across launches. Each entry identifies one exact build. |
| `WorkDelivery:RedirectSharedLibraries` | `true` | `WorkDelivery__RedirectSharedLibraries` | `workContent.redirectSharedLibraries` | | Redirect eligible requests and create verified shared copies on demand. Has no effect with an empty list. |

### Shared libraries

**Only approve code you can redistribute publicly.** Anyone can download a shared file once
Ayrport has verified it, even if its first use came from a private game. Choose a trusted
export and run `sha256sum index.wasm index.js` on the uncompressed files. Verify the source,
license and required notices before adding a digest. Keep game-specific code and assets private.

For example, these Helm values match the WebAssembly runtime and JavaScript loader from
Godot 4.7.2's single-threaded Web release template. Check your own files before using them.

```yaml
workContent:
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
`config.extraAppSettings` when `workContent.sharedLibraries` is populated.

| Backend key | Helm field | Value |
|---|---|---|
| `Name` | `name` | Unique label ignoring case, 1–128 printable characters, no leading or trailing whitespace |
| `Kind` | `kind` | `wasm` for a `.wasm` file or `javascript` for a self-contained `.js` or `.mjs` file |
| `Sha256` | `sha256` | Unique SHA-256 of the file, 64 lowercase hexadecimal digits |

The web app loads the first entry of each kind ahead, so that the first game finds its engine in the browser's cache. It waits until
Discover, Explore or the page of a title that needs WebAssembly has loaded and nothing more arrives, and stops when somebody opens a
title that doesn't need it. It tries once a day, and skips browsers that save data or use a phone's network, and visits in which
the page itself came at less than 5 Mbit/s. Put the build that most of your games use first.

1. Check that the [game wildcard](self-hosting.md#game-delivery) routes `shared.<RootDomain>`
   to the API. Deploy the list to every replica with redirects disabled. This prepares the
   public route and game content policy while keeping requests on each game's origin.
2. Once every replica has the list, enable redirects. Sessions opened before the policy
   changed may need a reload. On first authorized use the API verifies the file and stores
   a copy at `shared/sha256/<digest>` under `Storage:Root` or in the private release bucket.
   A smaller Brotli copy can sit alongside it with a `.br` suffix. The uncompressed file limit
   is 64 MiB. If the API cannot prepare a copy it serves the game file normally.
3. Launch two matching games with browser caching enabled and check the Network panel. The
   [host of a work](contracts.md#the-host-of-a-work) checks access each time, then redirects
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
| `CSP_WORK_SRC` | derived from `workContent` | The game origins, `https://*.games.example.com`: the app frames games there |
| `CSP_FRAME_SRC` | `frontend.csp.frameSrc` | Other origins to frame; usually empty |
| `CSP_SCRIPT_SRC` | `frontend.csp.scriptSrc` | Extra script sources; usually empty |
| `INSTANCE_NAME`, `INSTANCE_DESCRIPTION` | from `config.instance` | Page title and description before the app starts. The chart uses `config.branding.tagline` when there is no description |
| `INSTANCE_FAVICON`, `INSTANCE_SOCIAL_IMAGE` | from `config.branding` | Paths on the app's address. The social image also needs `INSTANCE_ORIGIN` |
| `INSTANCE_ORIGIN` | from `config.publicUrl` | The app's HTTPS origin, for absolute links in previews |
| `WORK_DELIVERY_ROOT_DOMAIN` | (not set) | In Compose, nginx forwards `g-l<launch id>.<root>`, `start.<root>` and `shared.<root>` to `API_UPSTREAM` on the app's public port. In Kubernetes the Ingress or HTTPRoute routes them all |

The frontend proxy allows 257 MiB for uploads under `/api`, those with an
[upload link](contracts.md#upload-links) included, 17 MiB for forms with a picture and 4 MiB for MCP messages. An ingress in front needs at least
the same (`proxy-body-size: 257m` for ingress-nginx) and WebSocket support for
the game services.

## Helm Secret keys

The chart reads these keys from `secrets.existingSecret`, or creates a Secret
with them from `secrets.*`:

| Key | Value | Required |
|---|---|---|
| `database-password` | `secrets.databasePassword`, generated once for the bundled PostgreSQL | with a database of your own, unless `externalDatabase.existingSecret` (with `passwordKey`) holds it |
| `accounts-client-secret` | `secrets.accountsClientSecret` | always: the secret of the client `<instance>-service` in Accounts |
| `delivery-check-key` | `secrets.deliveryCheckKey` | with creator sales or titles for sale |
| `ai-api-key` | `secrets.aiApiKey` | with `config.ai.provider` `gemini` or `anthropic` |

A missing required key leaves pods in `CreateContainerConfigError`. The
migration Job gets a hook-scoped copy of the database password only.
