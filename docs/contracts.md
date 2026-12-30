---
title: Ayrport implementation contracts
description: "The contracts between Ayrport's parts and with the games it runs: packages, processing, delivery, the bridge and player data."
---

These are the contracts between Ayrport's parts and with the games it runs, as built. How
workspaces, roles and publishing rights work, and what Ayrport asks Accounts, are in
[workspaces.md](workspaces.md); every setting is in [configuration.md](configuration.md).

Common tasks: [make requests with an API key](#api-keys) · [find a route](#api-families) ·
[package a game](#browser-game-package-and-processing) or [a story](#story-packages) ·
[understand a refused upload](#upload-failure-reasons) · [delete a player's data](#player-data)

## Ownership and entitlement

- `GameRecord.WorkspaceId` is the sole publishing owner. Mutations read the game first and check
  a path workspace ID only for consistency. Membership and entitlement are checked against that
  stored owner.
- `GameAccess.CanPublish` needs an active, unexpired owner entitlement and a matching
  Owner/Admin/Member. Viewer cannot publish. `PaidThrough` is exclusive, so equality with current
  time is expired.
- `GameAccess.CanPlay` requires a validated release that no moderator has hidden, active owner
  entitlement, publication where applicable, and the chosen audience. Team Viewers may play Team
  games. A named-person grant binds a stable subject. Anyone can play a published public or unlisted game,
  subject to the same checks of validation, hiding, entitlement and delivery.
- `AccountsWorkspaceAccess` answers `IWorkspaceDirectory`, `IWorkspaceMemberships` and
  `IWorkspaceEntitlements` from Accounts, with a client-credentials token, and fails closed when
  Accounts is unavailable. Its durable `serving_lost` event feed is consumed with a PostgreSQL
  cursor and atomically unpublishes games. Request-time access still rechecks current state.
- People grants bind a stable subject. Editors share by email with an invitation link: nothing
  looks the address up, so the answer is the same whether or not it has an account, and whoever
  signs in with that verified address and opens the link gets the grant (single use, seven days,
  only the token's SHA-256 stored). A share lists its address and never the person's subject;
  editors revoke shares by an opaque id. Rules and codes:
  [workspaces.md](workspaces.md#sharing-with-people).

## Authorization and isolation invariants

- Anonymous play is limited to published public and unlisted games. Only current workspace editors can
  preview a validated release. `Operator:Subjects` opens hidden titles, never a private preview, and
  chooses the titles of [the first page](#the-first-page) unless that is delegated.
- A moderator's decision to hide a title and a lost publishing right override every audience. `PaidThrough == now`
  is expired. An answer from Accounts is never cached as a lasting grant, and restoring a
  publishing right never republishes games by itself. The one bounded reuse of a check is a live
  game-services socket: a successful access and room check covers it for at most 5 seconds
  (`GameRealtimeRelay.MembershipRecheck`), so a lost right, a removal or a hidden title ends it at
  its first event no more than 5 seconds after the change. Every HTTP request is still checked. Two lists
  of what is public may be older: visitors without an account share the first page of
  [collections](catalog.md#the-same-from-the-api) for 30 seconds, and everybody the sitemap for ten minutes. What they link to is checked
  when it is opened.
- The app keeps its OIDC token in its own origin and sends it only to `/api` there. A game runs in
  a sandboxed iframe on its own origin, with its own CSP and permissions headers, no app token and
  a host-only [game cookie](#game-host-and-bridge). A state-changing `/api` request a browser marks
  `Sec-Fetch-Site: cross-site` or `same-site` is 403 `cross-site-request` unless its `Origin` is
  the app's; game origins are same-site with the app. Never set an
  authentication cookie for a parent domain shared with game origins. A cache in front of protected
  game files must authorize every hit. Only the operator can approve specific public
  [shared libraries](configuration.md#shared-libraries) for reuse outside a launch.
- A browser that already downloaded a game keeps those bytes. "Offline" means the next launch,
  file, catalog and save request is refused once the owner's publishing right has ended.
- Uploads are data, not builds: they never start a source build, a deploy or a workflow. A game's
  own source and assets keep their publisher's license. The SDK it includes is Apache-2.0.

## Assistant connections

[The connector contract](agents.md#server-contract) covers OAuth discovery, the workspace-scoped
MCP server, desktop ZIP uploads and authorization. Game hosts never serve these endpoints. The
connector can open a public player link or a Studio preview link. It never issues a launch ticket.

### Upload links

A save tool that misses files returns a link, `{App:PublicUrl}/send#{key}`. The key works for an hour, on these two routes only, and takes
the files of one draft, or pictures for the page of one title, in the name of the person who connected the assistant. Send it as `X-Upload-Link`. Any origin may call them, because
the box in a chat has an origin of its own. No cookie or token is read.

| Request | Answer |
|---|---|
| `GET /api/upload-links` | `{kind, title, artwork, state, problem, endsAt, files: [{kind, role, description, received}]}`. A file's `kind` is `picture`, `recording` or `build`. With `artwork` the files are pictures for the page, and each has a `role`: `logo`, `illustration` or `screenshot`. `state` is `Waiting` for files, `Checking` pictures and recordings, `Uploaded` for a build that the processor has, or `Failed` with a `problem` |
| `POST /api/upload-links/files/{index}` | The same, after it took the raw body as the file at that place in `files`, counted from 0. A file that has arrived already is a 409 |

A key that never was one, or has ended, is a 404 `upload-link-ended`. It ends after an hour, when the version is made or the last picture for a page
came, and when the assistant asks for a new one for the same title before a file came. A title can have a link for a version and one for its
page at the same time. The limits and checks are those of the Studio's uploads. The person's
role and the workspace's publishing right are asked again for each file. A link can't replace a file, read the workspace or publish. A plan whose files never
came is deleted a day after its link was made.

## Browser game package and processing

A package is a self-contained ZIP of built web files with `index.html` at its root, or inside a
single folder that holds everything else (`MyGame/index.html`, also nested: `MyGame/web/index.html`).
The inspector descends through such folders until it reaches entries side by side, and the release
holds the files relative to that folder. macOS's `__MACOSX/` metadata folder is ignored wherever it
is. A manifest is optional: a game or a
story can be a plain package without one. When present, `ayrport-game.json` sits beside `index.html`.

```json
{"schemaVersion":2,"runtime":"web","entrypoint":"index.html"}
```

Only `index.html` is mandatory. HTML can contain inline code; JavaScript, CSS,
images, audio, WebAssembly and nested asset directories are optional. `engine` may
be a non-empty descriptive string (for example `"phaser"` or `"godot"`); it does not
change runtime permissions or validation. Unknown schema versions, non-web runtimes,
custom/remote entrypoints and duplicate manifest properties are rejected.

The processor adds one file, for uploads of every kind: when a `<script src>` in `index.html` names `ayrport.v2.js` in the package (in any
folder) and nothing is there, the release gets the [SDK](game-services.md) of the processor's version at that path. A package that is
at its limit of files or size is accepted without it. The page itself never changes.

The optional v2 `gamelets` array declares up to 20 challenges, each running the same
`index.html` with a stable slug. Each object accepts only `slug`, `title`, `objective`,
`durationSeconds` and an optional `achievementId`. Duplicate or unknown object keys, repeated
slugs and invalid values cause `invalid-manifest`. The entire manifest must fit in 32 KiB.
See [Gamelets](gamelets.md#prepare-a-challenge) for a complete declaration and field limits.

### Story packages

Custom HTML, JavaScript and SVG stories can use the same self-contained web package.
The [official reader](../sdk/stories/README.md) is optional. A story with samples must declare
its public continuation routes in the v2 manifest. Keep scenes and private reading state out
of this declaration. The manifest still has one entry point and the same 32 KiB limit.

```json
{
  "schemaVersion": 2,
  "runtime": "web",
  "entrypoint": "index.html",
  "engine": "ayrport-stories",
  "story": {
    "version": 1,
    "routes": ["logbook", "postcard"],
    "excerpts": [
      {"slug":"blue-window","title":"The blue window","durationSeconds":30,"routeId":"postcard"}
    ]
  }
}
```

- The `story` extension accepts `version` 1, a required list of 1–256 unique `routes` and
  optional `excerpts` with up to 20 entries. Each route and excerpt slug uses 1–64 lowercase
  ASCII letters or digits with single separating hyphens. Excerpt slugs are unique in the release.
- Each `routeId` names an exact route in this release. Continue opens the same story. No
  alternate URL, raw save, objective or achievement is accepted. Each sample requires a
  single-line title of up to 80 characters and a `durationSeconds` integer from 1 to 120.
- Optional `suitability` is `general` by default. A `mature` excerpt requires a single line of
  `contentNotes` of up to 500 characters. General excerpts may also supply notes. A mature
  excerpt can be published only while its story is `mature` too.
- The processor and trusted verifier reject unknown or repeated story and excerpt fields,
  invalid targets, and any mixture with `gamelets`. The release worker checks the verified
  declarations against the parent kind before accepting the upload. Story declarations are
  exclusive to stories. Gamelets are exclusive to games.
- Uploading the package stores the verified destinations and sample declarations on that
  release. A publisher reviews and publishes each excerpt separately. A new release requires
  renewed approval, including when its declaration is unchanged.

### Web export compatibility

- Settings for each engine's web export are in the [engine guide](engines.md).
- Upload built static files, not source projects, development servers or native executables.
- Bundle dependencies and assets and use relative asset URLs. The game content policy blocks
  external APIs, CDNs and multiplayer servers.
- Use uncompressed web build files inside the ZIP. ZIP compression is fine, but serving
  precompressed `.gz`/`.br` files with engine-specific HTTP encoding headers is not supported.
- The current host does not enable cross-origin isolation for SharedArrayBuffer/threaded
  exports. Use single-threaded web exports. An accepted ZIP is not an engine certification;
  test its private preview in target browsers before publishing.
- Games run inside an iframe with scripts, same-origin storage and pointer lock permitted.
  Camera, microphone, geolocation, popups and top-level navigation are not supported.
- Cloud saves are optional: a game uses the [SDK](game-services.md) for them.

The package inspector allows at most 256 MiB ZIP bytes, 512 MiB expanded bytes, 2,000 files
and 4,000 archive entries including directories. It rejects paths that are unsafe or too long,
links, case-colliding names and malformed exports. Local processing
(`Processing:Mode=local`, Development only) extracts in a child process with an empty environment.
Job processing (`Processing:Mode=job`) stages the ZIP in a private upload bucket, has the
processing worker create one restricted processor Job with signed per-object URLs, verifies the
returned flat TAR/inventory/checksums again in that trusted worker, and writes immutable release
files into a private bucket. A malformed or truncated TAR is an invalid package. The worker deletes
the Job once the upload's result is recorded; a transient failure (storage, Accounts)
keeps it for the next pass, and Kubernetes removes a finished Job after 5 minutes regardless. Once
the result is recorded, the upload's source ZIP and the processor's output also leave the upload
bucket (a release keeps its validated files in the release bucket); a delete that fails is retried
by a sweep every minute, which also removes what uploads processed before this cleanup left behind.
No package analysis makes game code trusted; it always runs on a separate game origin.

Both processors automatically activate each validated upload if the uploader can still publish
and the game is neither published nor hidden. The game stays unpublished. Processing a package
for a published game preserves its active release until an editor explicitly changes it.

### Upload failure reasons

A refused package is an upload with `status` `Failed` and one of a fixed set of `errorCode`s. The
processor never reports free text: when it refuses a package its output is a single
`package-rejection.json` (`{"code":"<code>"}`, at most 4 KiB, beside nothing else), and the trusted
worker records the code only if it is one of the list below, otherwise `invalid-package`. Output
that is neither a rejection nor a verifiable release is `invalid-package` too. The upload's `detail`
says what to change, in the API's own words (`PackageRejections.Explain`). The studio and the upload
scripts show it, and the studio links the publishing guide's section named after the code
(`<Links:documentation>publishing/#<code>`).

The [publishing guide](publishing.md#if-the-upload-fails) explains every code:

- [`package-not-zip`](publishing.md#package-not-zip)
- [`package-too-large`](publishing.md#package-too-large)
- [`package-expands-too-large`](publishing.md#package-expands-too-large)
- [`package-too-many-files`](publishing.md#package-too-many-files)
- [`package-unsafe-path`](publishing.md#package-unsafe-path)
- [`package-duplicate-path`](publishing.md#package-duplicate-path)
- [`package-link`](publishing.md#package-link)
- [`package-missing-index`](publishing.md#package-missing-index)
- [`package-index-in-subfolder`](publishing.md#package-index-in-subfolder)
- [`package-invalid-manifest`](publishing.md#package-invalid-manifest)
- [`package-reserved-name`](publishing.md#package-reserved-name)
- [`invalid-package`](publishing.md#invalid-package)
- [`processing-failed`](publishing.md#processing-failed)
- [`retained-quota-exceeded`](publishing.md#retained-quota-exceeded)
- [`upload-expired`](publishing.md#upload-expired)
- [`game-retired`](publishing.md#game-retired)

After verification, and before the release is committed, the trusted worker makes a Brotli copy of
each release file that could shrink: at least 1 KiB and not an already-compressed format (images,
audio, video, archives, WOFF fonts, KTX2/Basis textures). It compresses only verified bytes and
never decodes anything a publisher sent. A copy is kept only when it saves at least a tenth of the
file; `ReleaseFiles.BrotliBytes` records its size. Files up to 1 MiB use quality 11 while the
release has spent less than 8 MiB on it, everything else quality 5, so a large Godot export takes
seconds. Copies live beside the release (`Storage:Root/encoded/<release>/br/<path>` locally,
`encoded/<release>/br/<path>` in the release bucket), go with it, and don't count against
`retained_bytes_mb`. [Shared library delivery](configuration.md#shared-libraries) can still compress matching files.

Workspace limits come with the publishing right, under the keys `games`, `published_games`,
`upload_bytes_mb`, `retained_bytes_mb` and `monthly_delivery_mb`
([workspaces.md](workspaces.md#limits)). Concurrent game creation and publication checks
are serialized in PostgreSQL. Retained bytes include release files, gamelet revisions and
image renditions. Each commit checks this total under the workspace's quota lock.
An editor can mark an inactive release for deletion; it becomes unavailable immediately and a
background worker deletes its local or private GCS files before freeing its retained-byte count.
The active release must be replaced before deletion. The releases of a title that a moderator has
hidden can't be deleted (409 `title-hidden`).

## Retention

No build or upload is deleted automatically unless an operator sets a period (`Retention:*Days`,
[configuration](configuration.md#retention)): builds of games whose publishing right ended,
builds of hidden games, inactive releases, and uploads that never finished. A period counts from the later of entering the state and the period first
being set, so the studio always gives the full period's notice. The inactive-release period
starts when a release becomes inactive, or on creation if it was never activated. The active
release is exempt from this particular period.

| Route | Who | Answer |
|---|---|---|
| `GET /api/workspaces/{id}/games/{gameId}/retention` | Owner, Admin, Member; no publishing right needed | `{builds: {reason: 'publishing-ended' \| 'hidden', since, removeAt} \| null, releases: [{releaseId, inactiveSince, removeAt}]}`, only for periods that are set and while the game has builds; `no-store` |
| `GET /api/workspaces/{id}/games/{gameId}/releases/{releaseId}/package` | Owner, Admin, Member; also after a lapse and while hidden; never a retired game | The release's validated files as a streamed ZIP (`application/zip`, an attachment, `nosniff`, `Content-Security-Policy: sandbox`, `private, no-store`); 10 a minute per person; 404 otherwise, 503 `package-unavailable` when storage can't be read |

The package is the editors' export: what the processor accepted, which can be uploaded again. Both
routes are under `/api`, which game origins never reach. A retention pass runs hourly on one
replica at a time, removes storage first and file and image rows after, is idempotent, and logs its
counts. The titles of a [deleted workspace](workspaces.md#a-deleted-workspace) don't wait for a period.

## Studio media

`settings.studioMediaEnabled` controls the private workspace library and manual editor tools.
All paths below are relative to `/api/workspaces/{id}`. Only signed-in workspace editors
can read files. The API checks membership again before storing a version.

- `GET /assets` lists immutable versions. `assetId` groups a history and `id` pins one
  version. `dependencies` and `usedBy` name versions. `titleUses` reports staged media,
  current drafts, release IDs and active placement. Private rights notes stay with editors.
- `POST /assets` reserves a new version for fifteen minutes. Send `name`, `rights`, `tags`,
  `kind`, `contentType`, `bytes`, lowercase `sha256` and `dependencies`. To update a project
  set `previousId` to its current version. Send the exact bytes to `PUT /assets/{id}`.
  There are at most 2,000 versions per workspace. Identical library content counts once
  within the workspace. Video, remote URLs and executable sources are unsupported.
- Originals are `image` or `audio`. Private JSON projects are `graphics` or `sound`.
  Sources and recordings are limited to 32 MiB. Raster images are limited to 16 MiB,
  vectors to 512 KiB. Destination validators apply separately.
- `GET /assets/{id}` downloads the private bytes. Verify the digest before use.
  `DELETE /assets/{assetId}?revision={id}` deletes the history only when it has no
  retained references and the head still matches. A stale or pinned history returns 409.
- A title image upload can add one multipart field `assetVersionIds` with up to 256
  comma-separated source version IDs. The media file still goes through normal processing.
  A master audio upload uses the same list in the `X-Ayrport-Asset-Versions` header.
  Only authenticated workspace editors can link library originals. Other titles and players
  never obtain access to the private originals.
- `GET /games/{gameId}/media-jobs` returns the current offer and the requesting person's
  recent jobs, 50 per page. Use `page=1` (default) and increment while `hasMore` is true.
  Optionally set `scope=voice`, `scope=audio` or `scope=image` (including edits). Scoped lists
  put pending jobs, ready results and retained accepted results ahead of history. Voice lists
  include jobs for other paragraphs so creators can cancel or reject them after edits. Only
  use a take when `transcriptSha256` matches the current paragraph's exact UTF-8 bytes.
  A request requires explicit approval of the current notice. Send `requestId`
  (a fresh UUID), `approved: true`, `notice` and `prompt` by POST. Include both `image` and
  `mask` for an edit. The `audio` and `voice` offers are optional. Send the corresponding
  `operation`, `rights: true` and a prompt or single paragraph. For voice, include `voice`,
  `language` and `pace`. Results are private WAV files until the creator places a mix.
  See [the gateway contract](configuration.md#image-generation).
- Under that route, GET `/{id}` for status, GET `/{id}/result` for reviewed bytes and POST
  `/{id}/accept` or `/{id}/cancel` to decide. Acceptance permits local insertion. No background
  result edits a project. When `chargePending` is true, ask the operator to reconcile that ID.

### Studio media problems

| Status | Code | Recovery |
|---|---|---|
| 409 | `asset-conflict` | Reload the asset and compare its current version before saving again. |
| 409 | `asset-in-use` | Check which title or saved version still uses the asset. Remove those references before deleting it. |
| 409 | `asset-limit-reached` | This workspace has reached 2,000 versions. Remove an unused asset before adding another. |
| 503 | `asset-unavailable` | Private storage is unavailable. Keep the local file and try later. |
| 409 | `media-job-conflict` | Review the current job and provider terms again before confirming. |
| 429 | `media-job-limit` | The provider allowance is unavailable. Check pending jobs and wait for capacity. |
| 429 | `media-job-charge-pending` | Wait for settlement. If the receipt is missing, have an operator [reconcile the charge](media-reconciliation.md). Do not replay the request. |

## Community remix grants

The interactive Studio uses these routes. API keys and connected assistants cannot accept
grants. A release is checked against current delivery rules, publication state and owner
access when offered and copied.

- `GET /api/remixes` returns an array of eligible offers, newest first. Each page checks
  up to 24 candidates. If the response includes `X-Ayrport-Next-Cursor`, pass its value
  as `?cursor=…` to check older offers, even when the array is empty.
  `GET /api/remixes/{grantId}` reviews a specific offer. Both routes return public
  metadata, permitted components, terms and credit.
- At `/api/workspaces/{workspaceId}/games/{gameId}/remix`, GET as the owner to review
  the exact subset and any active offer ID. POST `releaseId`, `digest`, `termsVersion`,
  `terms`, `credit` and `rightsConfirmed: true`. On 409 `remix-changed`, review the current
  release and terms and check for an existing grant before retrying. DELETE with `?grantId={grantId}` to withdraw.
- `POST /api/workspaces/{workspaceId}/remixes` accepts `grantId`, `digest`, `termsVersion`,
  `accepted: true`, a UUID `requestId`, `title` and optional `slug`. The server derives the
  content from the exact approved release under lock. No submitted project or payment
  setting is accepted. The workspace quota lock and existing creation receipt protect
  retries. A committed copy returns the same title when retried by that editor.
- The copy retains its private grant record and public `remixCredit`. Human editors may
  restore versions through Studio. Automation cannot export a copy or read a prior version.
  A copied game requires a native build. License, pricing, tips, support links, new grants
  and model requests remain restricted even after withdrawal or disabling new grants.
- Permanent retirement clears a title’s offers and its own acceptance. A different title’s
  acceptance keeps the IDs of the parties, release, terms, credit, digest, components and
  time until that title is retired. Administration exposes only the title relationship,
  public credit and hold status to an authorized operator.

## Drafts

What people write in Creator studio is kept in the workspace while they type, before a version has it. A story, a poem, graphics or a
track has at most one draft, which its editors share. Games can use the same draft when the project pilot is enabled.
API keys and assistant connections cannot access drafts or source snapshots.

| Route | Answer |
|---|---|
| `GET /api/workspaces/{id}/games/{gameId}/draft` | `{content, releaseId, revision, updatedAt, releaseRevision, files}`, or 204 without a draft. `releaseId` is the version it started from |
| `PUT .../draft` | Keeps `{content, releaseId, revision, files}` and answers `{revision, updatedAt}`. `content` is a JSON object of the editor's, up to 2 MiB. `revision` is the last one the editor read or saved, or null for the first: another one is 409 `draft-conflict` |
| `DELETE .../draft?revision=` | A version has it now, or somebody gave it up |
| `PUT .../draft/files/{sha256}` | A story or project asset, up to 32 MiB, before its draft names it. It isn't checked: that happens when a version is made of it |
| `GET .../draft/files/{sha256}` | The file for the title's editors, always as a download |

- `GET .../draft` returns the title's current `X-Ayrport-Release-Revision` even on 204. The body's `releaseRevision` is the
  decimal string saved with the draft and can be absent on older drafts. If they differ, compare versions before continuing.
  Every release insert, validation change and removal advances the counter, including assistant saves, uploads that finish
  out of order and automatic retention. A version's upload time cannot tell you which change committed last.
- To turn a saved working draft into a poem, graphic or track, Studio sends both `If-Ayrport-Draft-Revision` (the draft UUID)
  and `If-Ayrport-Release-Revision` (the counter) on `POST .../editions`. A mismatch returns 409 `draft-conflict`
  before committing a version. Clients that only append independent releases may continue omitting both.
- Send the current value as `If-Ayrport-Release-Revision` on `PUT` and `DELETE` alongside the draft revision. A change to
  either returns 409 `draft-conflict` without changing the draft or its file references. Reconcile both before retrying.
  A malformed header returns 400 `invalid-request`. Older clients that omit it still check the draft revision alone.
- A story's draft names in `files` only what the version it started from doesn't have. While there is such a draft, that version can't be
  deleted (409 `draft-needs-version`). A draft that names a file or a version that isn't here is refused with 409 `draft-files-missing`, and
  the editor sends the files again.
- Drafts and their files count toward `retained_bytes_mb`. A full workspace can still shorten a draft. A file that no draft names is
  removed after an hour unless a private source snapshot still uses it.
- Editors keep their drafts when the publishing right ends or a moderator hides the title. Deleting the title deletes them.

### Private game projects

`Projects:Enabled` defaults to false. With games enabled in the catalog, the switch sets
`settings.projectsEnabled` in `GET /api/config`. Only signed-in workspace editors can use these operations.
All paths below are relative to `/api/workspaces/{id}/games/{gameId}`.

- Save a game draft with `PUT /draft`, the release counter header and the current draft revision.
  Its `content` is a `game/project.v1` object with `kit` set to `lantern-v1` or `ember-v1`, simulation 1 and the pinned art digest.
  Unfinished rooms and courses may be saved. Other schemas remain readable and cannot be overwritten by this client.
  The 2 MiB draft may name up to 1,000 distinct title-local files in `files`. Upload each by SHA-256 first.
  `GET /draft` returns the sorted, distinct hashes attached to the current draft. Preserve them on every edit.
  For games an omitted list keeps the existing attachments and an explicit `[]` removes them.
  Reopening a saved version can reuse its hashes directly on the same title. Importing to a different title
  requires uploading each verified file to that title first.
- Send the built ZIP to `POST /uploads` with `If-Ayrport-Draft-Revision` and `If-Ayrport-Release-Revision`.
  Include `Ayrport-Project-Mode` to record the compiler profile. The default `full` omits a gamelet,
  `free` includes one and `standalone` identifies a separately packaged challenge from a game with at least two levels. Both revision headers
  are required together. Omitting all three headers keeps external ZIP uploads independent of drafts.
- A stale pair returns 409 `draft-conflict`. A reservation counts the frozen JSON against `retained_bytes_mb`
  and pins its exact file IDs without duplicating their storage. Insufficient space returns 402
  `storage-quota-exceeded`. The quota lock is released before streaming. A repeated submission of the same
  revision pair and mode returns the recorded upload, or 409 `upload-in-progress` while it is arriving.
  Abandoned reservations expire after an hour. Queued uploads follow normal processing and expiry.
- Verification binds only the matching upload ID, title and ZIP digest in the release transaction.
  Failures release the reservation. Later draft edits survive both outcomes. Invalidating a release
  deletes its snapshot and file pins. Erasing the title also removes pending reservations.
- `GET /releases/{releaseId}/source` returns a private JSON attachment with `content`, `files`, `revision`,
  `baseReleaseId`, `compiler`, `mode`, `inputSha256` and `outputSha256`, or 404 without a verified source.
  The input digest covers the original UTF-8 content text followed by the sorted, distinct file hashes,
  joined by LF. The output digest covers the uploaded ZIP. Download each file using `GET /draft/files/{sha256}`
  and verify the hash before reimport. The source records what the editor supplied. Compare a fresh build
  to the output digest before claiming reproducibility. The playable export remains `GET /releases/{releaseId}/package`.

### Private writing and game suggestions

Only a signed-in workspace editor can ask for a suggestion. API keys and assistant connections cannot.
Both routes are relative to `/api/workspaces/{id}/games/{gameId}`. Responses are private and uncached.
Assistance is off by default. Manual saves, preview, export and publication use their usual routes and permissions.

- For `notes` on a track, supply a `score` with instrument, bpm, firstBar, lastBar,
  lockedBars and up to 96 notes from unlocked bars. Select at most eight one-based bars.
  Each addition has bar, sixteenth step (0–15), length within the bar, pitch and velocity.
  Review all proposed additions against the same selection before accepting.
- `GET /draft/suggestions` returns `{enabled,provider,disclosure,actions,notice}`. An editor outside the pilot receives
  `false`, null provider and disclosure, and an empty list. A hidden or mature title is ineligible. Display the
  disclosure and the exact words or settings to be sent before requesting a proposal. Return the opaque notice with the
  request. A different provider, endpoint, model or disclosure requires another review (409 `suggestion-notice`).
- `POST /draft/suggestions` takes `{requestId,notice,kind,action,brief,revision,releaseId,releaseRevision}` plus the target
  below. Use a fresh UUID per deliberate request. Supply the draft UUID and its base release UUID, each explicitly
  null if absent, and the decimal string from the current release counter. The brief permits 2,000 UTF-16 code units.
  The provider sees the brief and selected words or settings. The server omits IDs, files and other scenes or levels.

| Kind | Action | Target and reply |
|---|---|---|
| `poem` | `draft` | Nonblank brief alone. Proposes a full poem |
| `poem` | `rewrite`, `breaks`, `critique`, `excerpt` | `start` inclusive and `end` exclusive are UTF-16 offsets in the saved poem. Replies give replacement text, whitespace changes, private feedback or a verbatim excerpt up to 1,000 characters |
| `story` | `outline` | Nonblank brief alone. Three connected scenes with two choices and two endings. The server assigns all IDs |
| `story` | `scene` | `sceneId` selects one saved scene. Returns prose only |
| `game` | `starter` | Nonblank brief alone. Chooses the built-in `lantern-v1` (2D) or `ember-v1` (3D) starter |
| `game` | `tune` | Nonblank brief, saved `levelId` and 1–133 reviewed `settings`. Returns up to 16 changes |

A passage can be up to 16 KiB UTF-8. A poem after replacement must fit 64 KiB.
Writing returns `{requestId,action,text,scenes,warnings}` with either text or story-format scenes.

Game actions require explicit operator opt-in. Replies contain `{requestId,action,kit,edits}`. A starter has no edits.
Settings and edits use `{field,value,target?}` with an integer value and a stable object ID only when required.
The server checks every submitted value against the draft. The provider works with numbered slots and bounds.
It cannot create objects or select unreviewed fields.

- Lantern supports `jump` (8–16, all rooms) and `timer` (rule ID, 0–60 seconds, zero keeps the door open).
- Ember supports `grip` and `acceleration` (1–10), `assist`, `thumb` and `steady` (0 off, 1 on),
  `bend` (point ID, −24 to 24 m), `gate` and `width` (gate ID, centre −36 to 36 dm and full width 8–80 dm).
  Recheck the combined geometry with the editor validator before practice and acceptance.

The response
never saves a draft. Recheck the editor, snapshot and selection, show a comparison, then use conditional
`PUT /draft` after acceptance. Critique has no edit. Undo is another conditional save.

A stale snapshot returns 409 `draft-conflict`. A repeated attempt returns 409 `suggestion-duplicate`.
At capacity expect 429 `suggestion-limit` and `Retry-After`. Other failures include 422 `suggestion-declined`,
503 `suggestions-unavailable` and 504 `suggestion-timeout`. Never retry automatically. Cancellation is best effort.
Ambiguous usage retains the full reservation for that UTC day. The 60-second lease controls concurrency only.
The operator ledger retains an attempt hash, workspace and person hashes, timing and token counts for 30 days.
Erasure clears the corresponding identity hash. It stores no prompt, reply or draft content.

## API families

| Route | Contract |
|---|---|
| `GET /api/config` | Anonymous: what the web page needs before it starts. `{app, signIn, account, customization, bugReports, textOnlyBugReports, supportAnswersBugReports, settings}`: the version, where to sign in, the account center's address, the instance's [name, look, links and menus](shared-settings.md), whether somebody takes bug reports, whether to omit screenshots, logs and page details, whether Support answers them, and the features, kinds and limits that are on. Nothing secret |
| `GET /api/api-keys/current` | The [personal API key](#api-keys)'s workspace ID |
| `GET /api/workspaces` | The caller's workspaces (`id`, `externalId`, `slug`, `name`, `kind`, `role`, `canPublish`, `paidThrough`, `entitlements`), from Accounts. `externalId` repeats `id`, and `entitlements` is always `included` with no features or limits: the pages every app shares read both |
| `GET /api/workspaces/{id}/games[?q=&kind=&state=&audience=&page=&cursor=&limit=]` | The workspace's titles for its editors, last changed first: `{items, nextCursor, total}`, 50 to a page or up to 100 with `limit`. `total` counts those on all pages. `page` is the number of a page, from 1, and its answer has no `nextCursor`. To read all titles, follow `cursor` instead: a title that is added meanwhile moves no other to another page. `q` finds words in the title and the slug. `kind` is `game`, `story`, `poem`, `image` or `track`, `state` is `Draft`, `Published`, `Offline` (it [went offline with the plan](workspaces.md#publishing-rights) and can return) or `Hidden` (by a moderator), and `audience` is `Private`, `People`, `Team`, `Unlisted` or `Public` |
| `POST /api/workspaces/{id}/games` | A new draft from its `title`, with a `kind` other than `game` and a `description` if you like; paid entitlement required. Without a `slug` it gets one made from the title. `work`, `tags` and `contentNotes` are optional too ([below](#game-page-details)). Without `work`, any kind but a game gets the workspace's name as its byline, English and, for a story, five minutes |
| `GET /api/workspaces/{id}/usage` | Editor-only counts for games, published games, `offlineGames` that went offline with the plan and can return, retained bytes, delivered bytes this UTC month, current limits, paid-through, and `hidden` while a moderator has hidden everything the workspace makes public |
| `GET\|PUT /api/workspaces/{id}/games/{gameId}` | Studio metadata, audience, [labels](labels.md#label-a-title), the game page's details and its display setting ([below](#game-page-details)) |
| `POST .../uploads[?version=]`, `GET .../uploads/{uploadId}` | Bounded ZIP upload, with an optional version label for its release, and processing status |
| `GET\|POST .../media`, `GET\|PATCH\|DELETE .../media/{mediaId}`, `PUT .../media/order` | Logos, galleries and graphics posts support upload (checked and converted by the processor, then polled), alt text and captions, order, removal ([media.md](media.md)) |
| `GET /api/works/{gameId}/images/{mediaId}/{rendition}` | [Graphics](native-studio.md#publishing-api) keep the `image` kind and existing URLs. Each edition can mix up to eight files. The `preview` and the small `thumb` are still WebPs, and `full` serves WebP or [self-contained SVG](media.md#svg-graphics). |
| `GET /api/games/{gameId}/media/{mediaId}/{rendition}`, `GET .../media/{mediaId}/{rendition}` | WebP bytes (the access of `GET /api/games/{gameId}` for players), or [SVG](media.md#svg-graphics) for the `full` rendition of a drawing. `HEAD` returns the same headers without the bytes. |
| `GET .../releases`, `PATCH\|DELETE .../releases/{releaseId}`, `PUT .../active-release` | Validated releases (`{id, createdAt, sha256, bytes, version, notes}`), editing the version and notes ([workspaces.md](workspaces.md#release-versions-and-notes)), activation (409 `title-hidden` while a moderator hides the title) and inactive-release cleanup |
| `GET .../releases/{releaseId}/package`, `GET .../retention` | A release's files as a ZIP for its editors; the retention notice ([above](#retention)) |
| `GET .../stats[?days=30]` | The game's plays for its editors over the last 1 to 30 UTC days ([below](#plays)) |
| `GET .../boards`, `PUT\|DELETE .../boards/{board}` | The game's scoreboards for its editors: title, order and format; make a board before the game scores on it, or delete one with its scores ([below](#scoreboards)) |
| `GET\|PUT .../achievements` | Current achievements and player and preview unlock counts for editors ([below](#achievements)) |
| `PUT .../publication` | [Publish the reviewed build](#publication) to the chosen audience, or unpublish. Requires an editor. Publishing also requires plan access, available quota and a title that isn't hidden |
| `POST /api/workspaces/{id}/games/return` | Publishes again every title that [went offline with the plan](workspaces.md#publishing-rights) (`state=Offline` in the list above), until a limit refuses one. Answers `{restored, offline}` |
| `POST .../delete` | Owners and Admins delete the game for good, confirming with its slug as `confirm` ([workspaces.md](workspaces.md#deleting-a-game)) |
| `GET .../people`, `DELETE .../people/{shareId}` | Named-person play grants, listed and revoked by an opaque id |
| `GET\|POST .../people/invitations`, `DELETE .../people/invitations/{invitationId}`, `POST .../{invitationId}/renew` | Invitations to play, for an email address (emails the link and answers it, once); withdraw; make an expired one work again |
| `GET /api/share-invitations`, `POST /api/share-invitations/{invitationId}/accept`, `.../decline`, `.../ask` | Share invitations to the caller's verified email; accept with the link's token (play access), decline, or ask for a new one after it expired |
| `GET /api/me/shares` | The titles shared with the caller, by title: `{gameId, gameTitle, kind, sharedBy, expiresAt}` each. Only published ones |
| `POST /api/reports` | Reports a `title`, `comment` or `collection` to Accounts: `{kind, id, category, reason?}`. `category` is `spam`, `harassment`, `unsafe`, `illegal`, `copyright`, `impersonation`, `malware` or `other`, and `other` needs a reason, which has up to 1,000 characters. 204; 404 for what the person can't see. See [moderation](workspaces.md#moderation) |
| `GET /api/games` | Public catalog, 24 a page: `{items, nextCursor}`. Send `nextCursor` back as `cursor` for the next page, with the same filters; it is null on the last one. `sort` is one of the [catalog's orders](#catalog-order-plays-and-likes), `q` [searches](#catalog-search) in up to 100 characters, `label` keeps those with a [label](labels.md#filter-by-labels), `mobile=true` the mobile-friendly ones, and `controller=true` those played with a gamepad. `featured=true` keeps those [chosen for the first page](#the-first-page) |
| `GET /api/games/{gameId}` | Authorized details with the ready `media`, `labels`, [page details](#game-page-details), `plays` and `likes` as players see them ([live details](#live-details)). Use `?preview=true` for an editor preview |
| `GET /api/workspaces/{workspaceId}/team-works` | Everything published to this Team, for its members, Viewers included: games, stories, poems, graphics and music. The cards, filters, orders and paging of [`GET /api/works`](catalog.md), without `maker` and `following`. Titles with mature themes come with their notice. 404 for anyone else and for an unknown workspace. Never cached |
| `GET /api/games/{gameId}/similar` | "More like this", with the access of `GET /api/games/{gameId}`: up to 6 other catalog games sharing one of its [labels](labels.md) of the first type that it has, popular this week first, as catalog cards (`[]` for a game without labels) |
| `PUT\|DELETE /api/games/{gameId}/featured` | When selection is local, an operator chooses a game or story [for the first page](#the-first-page), or takes it out (204, both idempotent, 404 for other people, 409 `not-featurable`) |
| `PUT\|DELETE /api/games/{gameId}/like` | A signed-in player likes the game or takes the like back (both idempotent), with the access of `GET /api/games/{gameId}` (404 otherwise, 401 `sign-in-required` signed out; 30 a minute): `{liked, likes}` |
| `GET /api/games/{gameId}/scores` | The game's published scoreboards for its page, with the access of `GET /api/games/{gameId}`: `[{board, title, order, format, decimals, players, topScore, myScore, myRank, top: [{rank, player, score, mine}]}]` by board name, boards with published scores only; `topScore` is the best by the board's order, `top` its ten best with the `player` as a [profile](#people) (null: [anonymous](#player-names); never player ids), with the caller's own best and rank (ties share a rank; null when they have no score or aren't signed in) and `mine` on their own entry; never preview scores ([below](#scoreboards)) |
| `GET /api/games/{gameId}/achievements` | The game's achievements for its page, with the access of `GET /api/games/{gameId}`: unlock rates among recent players and the caller's own unlocks; hidden ones only once unlocked ([below](#achievements)) |
| `GET\|PUT /api/me/player-name` | Whether games and scoreboards name the signed-in player ([below](#player-names)) |
| `POST /api/games/{gameId}/launch` | One-use, 60-second fragment ticket for authorized play or publisher preview (`?preview=true`, of a chosen validated release with `&release={releaseId}`) |
| `POST /api/games/{gameId}/launches/{launchId}/report` | What the player page says about a play: load time, time played, where the player came from, device and script errors ([below](#plays)) |
| `GET /api/games/{gameId}/saves` | List the signed-in player's own slots for this game |
| `GET\|PUT\|DELETE /api/games/{gameId}/saves/{slot}` | Read, save (`{data, requestKey?}`) or delete a slot via the app. Create with `If-None-Match: *`, update or delete with the current `If-Match` ETag |
| `GET /api/me/saves`, `GET /api/me/saves/export[?gameId=]` | Signed-in player's save inventory and JSON export (every save, or one game's), independent of publisher/game access |
| `GET\|DELETE /api/me/saves/{gameId}/{slot}` | Read or delete the player's own saved slot after access loss; delete requires its current ETag |
| `DELETE /api/me/saves/{gameId}`, `DELETE /api/me/saves` | Delete every slot of one game, or of every game (idempotent) |
| `GET /api/me/recent-games` | The signed-in player's recently played games they may still play ([below](#plays)) |
| `GET /api/notifications`, `GET .../count`, `POST .../seen`, `POST .../read` | What happened that is about the caller ([below](#notifications)) |
| `GET /api/jams`, `GET /api/jams/{id}` | Game jams, and one with its entries ([below](#game-jams)) |
| `POST /api/me/data/delete` | Delete the caller's [player data](#player-data) after they repeat their email address or subject. |

A game launch returns `{embedUrl, contentOrigin,
bridgeNonce, expiresAt, canSave}`. `embedUrl` contains only an opaque one-use ticket in its URL
fragment; it never contains an OIDC bearer.

All denied private game metadata and files use non-disclosing 404 responses. Publisher plan
errors are separate from an Accounts outage, which returns 503 `accounts-unavailable`. String enum JSON and
camelCase fields follow the shared .NET/Angular conventions.

### People

A **profile** in an answer is `{id, kind, handle, name, picture}`. `id` is the workspace's ID, `kind` is `person` or `team`, and
`picture` is under `/api/pictures/{picture}`. `handle` is null where there is no page to open: next to a title that isn't
public. The routes are the same in every app that uses the same Accounts, where people edit
[their profile](workspaces.md#handles-and-profiles):

| Route | Purpose |
|---|---|
| `GET /api/profiles/me` | `{needsHandle, profile}`: whether the signed-in person has to choose a handle first |
| `GET /api/profiles/{handle}` | `{id, kind, handle, name, picture, bio, links, team, followers, following, youFollow, hidden, editUrl}`, for whoever has something public here. A handle they had before leads to them too |
| `GET /api/profiles/{handle}/followers`, `/following` | `{items: [profile], nextCursor}`, the newest first |
| `PUT\|DELETE /api/profiles/{handle}/follow`, `/block` | The person follows or blocks, or no longer does, in every app (204) |

[`GET /api/works?maker={id}`](catalog.md) has the titles of one of them, and `GET /api/collections?maker={id}` their collections.

### Notifications

`GET /api/notifications` answers `{items, nextCursor}`, the newest first and 30 a page:
`{id, kind, text, createdAt, readAt, by, quote, place, url}`. `text` is the whole sentence, `by` the name of who wrote a
comment or the address of who asks, `quote` the comment or the reason of a refused upload, `place` the workspace, and `url` an address of the app.
`kind=comment,reply` keeps some kinds, and `unread=true` leaves out what the person has opened.

| `kind` | Who gets it |
|---|---|
| `comment` | Owners, Admins and Members of the title's workspace, except for their own comments |
| `reply` | The author of the comment that was answered |
| `upload` | Who uploaded the build, when it is ready or refused |
| `invitation-asked` | Owners, Admins and Members of the title's workspace, when somebody whose invitation expired asks for a new one |
| `title-hidden` | Owners, Admins and Members of the workspace whose title a moderator hid |
| `comment-hidden`, `collection-hidden` | Who wrote or made it |

Accounts emails `comment`, `reply` and `invitation-asked` to people who haven't seen them after ten minutes, all of them in
one email, unless they turned such emails off there. It writes to people itself about what a moderator hid.

The entries are read from what is there: a comment that was withdrawn, or a title that a moderator shows again, has none any
more. A comment that has spoilers isn't quoted.

`GET /api/notifications/count` answers `{count}`, up to 100: unread and newer than the last `POST /api/notifications/seen`,
which the page sends when it opens. `POST /api/notifications/read` with `{ids}` marks up to 100 entries as read, and without
`ids` all of them. Both answer 204.

### Game page details

For a listing edit, send the opaque `stateToken` returned by the studio's
`GET /api/workspaces/{id}/games/{gameId}` with the title, description and audience in
`PUT` to the same URL. Use the version the editor saw. Missing, stale and wrong-game
tokens return 409 `game-conflict` on an otherwise valid request, and one without a title, description
or audience is a 400. While a moderator hides the title, every edit is refused with 409 `title-hidden`. Preserve unsaved
edits, read the latest listing and review the audience before retrying. A successful
save returns the new `stateToken`.

The studio's `PUT` also takes, each omitted or null to keep it:

- `controls`: how to play, plain text up to 1,000 characters (trimmed; line breaks kept).
- `inputDevices`: any of `keyboard`, `mouse`, `touch`, `gamepad` (stored in that order, without
  duplicates).
- `labels`: every [label](labels.md#label-a-title) of the title, of any kind.
- `tags`: up to 10 words or phrases of up to 30 characters each that people may search for, such as another name for
  the kind of game. Trimmed, without repeats in any case, in the publisher's order; people see them on the title's
  page. Any kind of title takes them.
- `work`: who made a story, poem, graphic or track, and how. A game has none. `author` (the byline, up to 160 characters) and
  `language` (a tag such as `en` or `pt-BR`) are needed. `credits` (up to 2,000 characters), `license` (250), `process`, how it was made
  (4,000), and `accessibility` (up to 12 features of 60 characters) are optional. A story also has `minutes`, from 1 to 1,440, and `narrated`.
- `mobileFriendly`: the publisher says the game works on a phone.
- `suitability`: `general` (the default) or `mature`, and `contentNotes`: what to know before opening it, plain text up to
  500 characters. Send the two together. A mature title needs notes. A poem, graphic or track is always `general`, and can
  have notes.
- `supportUrl`: the publisher's own page for tips or a shop, a full `https` address of up to 500 characters with a public
  host name and no port, name or password. Empty takes it away. Any kind of title takes it. It is stored in its normal form,
  with the host name in ASCII.
- `color`: what the top of the title's page stands on, as `#rrggbb`. Empty for none. Any kind of title takes it, and it is stored
  in lower case. The words on it are black or white, whichever is easier to read.
- `displayMode`: how the play page frames the game: `wide` (16:9, the default), `standard` (4:3),
  `portrait` (9:16) or `fill` (all the available space). Phones and short landscape windows
  start in `fill` and offer the configured ratio as a toggle. Fullscreen fills the screen in
  every mode.

Players see who made a title as its `maker`, a [profile](#people). The studio view includes `controls`, `inputDevices`, `labels`, `tags`, `mobileFriendly`,
`displayMode`, `suitability`, `contentNotes`, `supportUrl`, `color` and `liveMetadataRevision`, the revision visible to
players.

Players' game views (`GET /api/games`, `GET /api/games/{gameId}`, `GET /api/me/recent-games`) add
`labels`, `inputDevices`, `mobileFriendly`, `displayMode`, `suitability`, `contentNotes`, `color` (null for none), `maker` and
`releasedAt` (when the active release was made); the game's own page also has `tags`, `controls`, `supportUrl` (null for none) and `release`: the
active release's `{version, notes}` as its publisher wrote them (plain text, notes with `\n` line breaks;
null when it has neither). Edits to the active release's version or notes appear on its page immediately.

### Mature themes

`GET /api/games` and `GET /api/stories` leave out titles whose `suitability` is `mature`; `includeMature=true` lists them too.
Until someone chooses to see such a title, its card and its own page hold only its name, kind and `contentNotes`, with
`requiresAcknowledgement: true`, and a launch answers 404. `POST /api/games/{gameId}/acknowledge` with
`{"contentNotes":"…"}`, the exact notes, records the choice: 204 and a cookie for this browser session and this person,
or 404 when the notes are other ones now. This works for stories too. Changed notes ask again, also for a launch that is
already open. The choice gives no access and is no check of someone's age.

[Explore](#the-explore-feed) shows them only with `includeMature=true`. The first page's rows, similar titles, link previews and
embeds never show a mature title.

### The first page

An [operator](workspaces.md#operators) chooses titles with `PUT /api/games/{gameId}/featured` and takes them out with `DELETE`. Only
a public game or story with a picture, without mature themes and not hidden, can be chosen (409 `not-featurable`).
`GET /api/games?featured=true` and `GET /api/stories?featured=true` list the chosen ones that the catalog would show
anyway. A title's own page has `featured`, `true` or `false`, for operators; it is null for everyone else.

With [delegation enabled](configuration.md#delegating-featured-titles) both write routes disappear and `featured` is
null for everyone. The public catalog still filters the selection on every read. Only the private service uses
`/internal/administration/v1`. Each request requires a 45-second HS256 token from Administration for this instance,
operator and capability. Every list and action token also binds the SHA-256 of the exact manifest bytes in
`manifest_sha256` as lowercase hexadecimal. Private installations recheck admission on each call, including retries.
An Accounts bearer token or API key cannot substitute. Requests from browsers are refused.

Use `iss` and `azp` of `administration`, `instance` equal to the configured ID, `aud` of `administration:<instance>`,
the operator's `sub`, a fresh UUID for `jti`, equal `iat` and `nbf`, and `exp` exactly 45 seconds later. The
`capability` is `manifest`, `titles.read`, `titles.feature`, `titles.unfeature` or a delegated [jam operation](#game-jams). For actions add the lowercase
UUID in `request_id` and a lowercase hexadecimal digest in `body_sha256`.

| Private path under that prefix | Operation |
|---|---|
| `GET /manifest` | Returns version 1 and the reviewed `titles` columns and actions. The compact bytes for instance ID `ayrport` are in `backend/Ayrport.Tests/Api/Fixtures/administration-manifest.json` |
| `GET /resources/titles` | Returns up to 25 items. Search live titles with `q` (100 characters) and filter with `view=featured` or `view=available`. Without a search, a selection no longer visible appears without its name or creator so it can be withdrawn. Continue with `cursor` until `nextCursor` is null |
| `GET /resources/titles?view=retired` | Read-only [retired creator titles](creator-marketplace.md#reviewing-retired-titles) for this instance, newest first. Same page limit and `titles.read` permission. Search by exact UUID, creator resource or payment search string. Each row has the title UUID, payment search in `title`, UTC `retiredAt`, empty `maker` and `status`, and no actions |
| `POST /resources/titles/actions/feature` or `unfeature` | Send `itemId`, `revision`, `reason` (up to 500 characters, may be empty) and a UUID `requestId`. The token binds the ID and SHA-256 of the exact body. An identical retry returns the original receipt even after a later change |

A refused delegation returns 403 `administration-denied`. A changed title returns 409 `stale-revision`, and a reused
request ID with different inputs returns 409 `request-conflict`. Refresh before choosing again. Ayrport stores the request
ID, a fingerprint, the resulting revision and time with the change. Administration keeps the reason and operator audit.

### Artifact moderation evidence

For a feature-eligible artifact, the signed Administration title list includes the active release ID,
live suitability and the SHA-256 digest of each approved preview in the existing `status` column.
Only live slots whose revision matches that release, declaration and preview entry point qualify.
An unavailable featured row can still be withdrawn but omits this evidence. Feature selection is
title-wide. Its revision protects changes to the title. Refresh before comparing a report with live
previews, since a slot can be withdrawn independently of the title.

A report on a preview targets the parent title. The report version incorporates the release, live metadata
revision and approved preview revisions. When report copies are enabled, the copy includes the listing,
rating and digest references. No project source, preview files, private images or raw manifest are attached
for a web artifact. Disabling copies keeps the references out of Support. Compare the stored references
with the current release before taking action. A mismatch can indicate a newer edition or a withdrawn slot.
Hiding a title also removes its previews from discovery and blocks further launches and file requests.
A restoration reinstates eligibility checks and does not independently approve a replacement preview.

### Game jams

The [founding catalog](configuration.md#founding-catalog) disables jam discovery and creation. Otherwise, with
`Administration:JamsEnabled`, `canManage` is always false and upcoming themes stay private. Public management routes are
absent. Editors can still withdraw their own entries, and ordinary entry and voting rules still apply.
The operator permissions described below are local without it.

Review
`backend/Ayrport.Tests/Api/Fixtures/administration-jams-manifest.json` for instance ID `ayrport` before pinning it.
Use the same private prefix, token rules and action envelope as [featured titles](#the-first-page).

| Resource and capability | Behavior |
|---|---|
| `GET /resources/jams` with `jams.read` | Includes confidential themes |
| `POST /resources/jams/actions/create` or `edit` with `jams.create` or `jams.edit` | To create a jam send `new` as `itemId` and `revision`. Add `values` containing all six strings from the form. Use `title`, `theme`, `description` (empty allowed), `startsAt`, `endsAt` and `votingEndsAt`. Use increasing UTC timestamps ending in `Z` with seconds and up to seven fractional digits |
| `POST /resources/jams/actions/delete` with `jams.delete` | Delete the jam and its entries and votes, preserving all titles |
| `GET /resources/jam-entries` with `jam-entries.read` | Shows jam title, game ID and time of entry. Keep the item ID and revision opaque |
| `POST /resources/jam-entries/actions/remove` with `jam-entries.remove` | Remove that entry and its votes |

An action body can be up to 32 KiB. Omit `values` for operations without a form. Use a new request ID for each
change and the same ID and payload for retries. Read again on a stale revision.

An [operator](workspaces.md#operators) runs a jam: a theme, a time to make a game for it, and a time to vote. `phase` follows from
its three dates: `upcoming` before `startsAt`, `open` before `endsAt`, `voting` before `votingEndsAt`, and then `over`.

- `GET /api/jams` answers `{items, canManage}` for anyone: up to 100 jams, the one that starts last first, each `{id, title, theme,
  description, startsAt, endsAt, votingEndsAt, phase, entries}`. `entries` counts those that are public now. `theme` is null
  until the jam starts, except for operators, who have `canManage`.
- `GET /api/jams/{id}` answers `{jam, canManage, entries, enterable, votesLeft}`. An entry is `{game, mine, voted, votes}`, with the
  catalog's card, and only what the catalog would show now is in it. `mine` says that the caller belongs to its workspace. `votes`
  is null until the jam is over; then the entries with the most votes come first, and until then the order changes every day.
  `enterable` is what the caller can enter while the jam is open.
- `PUT /api/jams/{id}/entries/{gameId}` enters a game in place of its workspace's earlier entry, for an editor of it. The jam has to be
  `open` (409 `jam-phase`), and the game public and added after the jam started (409 `not-enterable`). A jam takes 200 entries (409
  `jam-full`). `DELETE` takes it out at any time, with its votes, for an editor or an operator.
- `PUT /api/jams/{id}/votes/{gameId}` votes for an entry during `voting` (409 `jam-phase`), and `DELETE` takes the vote back. Each
  signed-in person has 3 votes (409 `no-votes-left`), and none for a game of their own workspaces (409 `own-entry`). Nobody sees who
  voted for what.
- `POST /api/jams`, `PUT /api/jams/{id}` and `DELETE /api/jams/{id}` are for operators (404 for anyone else), with `{title, theme,
  description, startsAt, endsAt, votingEndsAt}`. The dates can change at any time. Deleting a jam deletes its entries and votes, never
  the games.

All of these answer 204 except the reads, `POST` (201) and an operator's `PUT` (200), which answer the jam.

### Catalog search

`?q=` on `/api/games`, a team's games, `/api/stories` and `/api/works` takes up to five words. A title matches when each
word appears, in any case, in its description or among its names: the title, who made it (their name and `@handle`) and its author, its [labels](labels.md) and tags,
what it is ("game", "poem") and on which devices ("controller"). In the popular
order, the titles most like the words come first. When nothing matches as typed, the first page shows the titles with names
close to the words instead, for typing mistakes, and is the only one.

### Public pages

A link that someone posts shows the title, text and picture of the page it opens, because the web server puts them into
the page it sends. It asks `GET /api/pages/titles/{id}`, `.../collections/{id}`, `.../jams/{id}` or `.../profiles/{handle}`, which answer HTML elements for
the page's `head` with every value escaped, and 404 for what a visitor without an account can't open. A title with
mature themes keeps the site's own head. An unlisted title or collection can still show a picture and text
when someone shares the link. Its head includes `noindex`. The [static body and structured data](#public-title-previews)
are available only for listed titles.

`GET /api/pages/titles/{id}/card` is a small page that any site may frame. It shows the same title, text and picture, with
a link that opens the title here. It has no script, and answers 404 with a card that says so for a title that has no
head above, or an unlisted one. The app's own pages and running games still refuse to be framed by other sites.
The card endpoint uses the catalog's rate limit.

`/sitemap.xml` lists up to 50,000 public titles and collections in total, most recently updated first.
The API caches the result for ten minutes. Changing the query string does not refresh it.
`/robots.txt` keeps search engines away from pages that start a game, because each start uses the creator's
traffic, and from people's own pages. With [`publicAccess` or `discovery`](configuration.md#what-people-can-do-here) off it keeps
them away from everything.

The head and preview endpoints and `/sitemap.xml` share one limit for everybody, with a burst of
600 requests and a refill of 60 per second. If a head request exceeds the limit, the page keeps
the site's own head. The limit does not apply to `/robots.txt`.

### Public title previews

A listed title’s canonical URL stays the same when its name changes. Links of the form
`/games/foldwright--{id}` redirect to `/games/{id}` with HTTP 308, preserving the query. The same alias
works for stories, music, graphics and poetry. Only the original address belongs in the public sitemap.

The public head includes JSON-LD for the medium. Before the app mounts, nginx can also include
`GET /api/pages/titles/{id}/preview`. This returns static HTML for a listed title, with a description,
available cover, controls and public screenshots for games, and links to other public titles. It never
launches the game. Browsers that run scripts don't show it, and the app replaces it on startup. A failed preview leaves the app shell intact.
Unlisted, private and restricted titles never get this preview, even for their publisher.

### Publication

An editor publishing through `PUT .../publication` sends the target they reviewed
on `GET .../games/{gameId}`. Use `metadataRevision` for `revision` and
`liveMetadataRevision` for `liveRevision`. For example:

```json
{"published":true,"expected":{"revision":3,"liveRevision":3,"audience":"Team","activeReleaseId":"15386439-0568-465a-aa3b-b5bfcd86b81a"}}
```

If the target is missing or stale, an otherwise valid publish returns
409 `game-conflict`. Show the user the current build and audience before
trying again. Studio includes the reviewed `stateToken` in `expected` when publishing
and taking a title offline. The server checks any supplied target in both directions.
Older interactive clients may still send `{"published":false}` without a target.

### Live details

Editors can publish a game directly after choosing an audience and activating a validated
release. A published game stays published when its audience changes, and the change applies at once. Only Private takes it
offline. Unlisted and Public need a workspace with a handle, as publishing for them does. Choosing Team in a Personal workspace returns
400 `team-required`. Activating a different validated release on a published game switches
the build for new launches.

A saved listing change updates the game's player-visible details and metadata revision
together. This includes title, description, labels, controls, supported devices, mobile
support, achievements, board titles and [ready media](media.md#live-images).
The display mode applies immediately without changing the metadata revision.
[Game previews share saves and preferences](publishing.md#4-try-the-private-preview). Story previews use temporary reading state and excerpts cannot save. A title that a [moderator hides](workspaces.md#moderation)
can't be played or changed until they show it again, and then is as it was.

### API keys

`GET /api/workspaces/{slug}/api-keys` answers `{items}`: the caller's keys for this workspace, newest first, and
everyone's for its Owners and Admins. Each has `id`, `name`, `prefix`, `scopes`, `createdAt`, `expiresAt`,
`lastUsedAt`, `mine` and, for those who see everyone's, `owner`. The address here is the workspace's `slug`, not its ID.
`POST` to the same URL accepts `{name, scopes?, expiresInDays?}` and returns 201 with
`{secret, key}` once, with `Cache-Control: no-store`. Use a name of 1–80 characters, include
`ayrport.read` (the default), and choose 1–365 days (default 90). A scope that the person can't use in this workspace
now is refused (422 `scope-not-allowed`). The limit is 20 active keys
per person per workspace. `DELETE .../api-keys/{keyId}` revokes one immediately: the caller's own, or anyone's for an
Owner or Admin. Only a person who signed in can manage keys. A key stops when its person leaves the workspace, and is
deleted soon after.

Send `Authorization: Bearer <key>`. The server stores a SHA-256 digest and a short prefix for
identification. It checks expiry, membership, role and publishing access on each request.
`GET /api/api-keys/current` accepts a personal API key and returns only `{"workspaceId":"…"}`
with `Cache-Control: no-store`. Use that ID in the workspace path, even if you know the slug.

Keys work on the [MCP server](agents.md#server-contract), the discovery endpoint above
and the routes below. Relative paths start at `/api/workspaces/{id}` for the selected workspace.

| Scope | HTTP operations |
|---|---|
| `ayrport.read` | `GET /api/games` (public catalog), `GET team-works`, `GET usage`, `GET games`, `GET games/{gameId}` and its `stats`, `releases` and `uploads/{uploadId}` |
| `ayrport.read` | Under `games/{gameId}/` use `GET media`, `GET media/{mediaId}`, `GET` or `HEAD media/{mediaId}/{rendition}`, `GET boards` and `GET achievements` |
| `ayrport.write` | `POST games`, `PUT games/{gameId}`, `POST games/{gameId}/uploads`, `PATCH games/{gameId}/releases/{releaseId}` |
| `ayrport.write` | [Upload a ZIP in parts](publishing.md#upload-a-zip-in-parts) with `POST games/{gameId}/upload-parts` and `POST games/{gameId}/upload-parts/complete` |
| `ayrport.write` | Under `games/{gameId}/` use `POST media`, `PATCH` or `DELETE media/{mediaId}`, `PUT media/order`, `PUT boards/{board}` and `PUT achievements` |
| `ayrport.read` | `GET games/{gameId}/gamelets` and `POST /api/games/{gameId}/gamelets/{gameletId}/launch` in editor preview mode |
| `ayrport.write` | `POST games/{gameId}/gamelets` and `POST games/{gameId}/gamelets/{gameletId}/revisions` |
| `ayrport.write` and `ayrport.publish` | `PUT games/{gameId}/gamelets/{gameletId}/publication` |
| `ayrport.publish` | `PUT games/{gameId}/active-release` and `PUT games/{gameId}/publication` |
| `ayrport.read` | `GET /api/collections`, `GET /api/collections/{id}` and `GET` or `HEAD` of its cover, with a key of a Personal workspace |
| `ayrport.write` | `PUT /api/collections/{id}`, and `PUT` or `DELETE` at its `/cover`, for a private collection, with a key of a Personal workspace. A shared one also needs `ayrport.publish` |

[Collections](catalog.md#curate-a-collection) belong to a person, not to a workspace. A key made in a Team's workspace
gets `403 insufficient-scope` for them. With a key of their Personal workspace, a script sees and saves the collections of
the key's owner. Only the owner can delete one, in the app.

Studio operations still require an editor. Changing the audience, editing a live listing or
editing its active release requires both Write and Publish. That includes edits to
[media](media.md#api), [scoreboards](#scoreboards) and [achievements](#achievements) on a
published game. A key without a scope it needs gets `403 insufficient-scope`.
Use Studio to delete boards. `PUT achievements` replaces the whole list. To preserve
concurrent edits, read the game's `stateToken` before reading the current list, then pass it
alongside `achievements` in the PUT body. A stale token returns 409 `game-conflict`.

Supply the game's current
`stateToken` for edits and activation. Include the [reviewed target](#publication) when
publishing or unpublishing. Reload and review again after a conflict. API keys cannot manage
members, credentials or player data, delete games or collections, or report anything.

## Scoreboards

A board is a game's named list of players' best scores (`scores.submit`, [SDK setup](engines.md#game-services)).
A game has at most 32, published and preview partitions together. Players can't make one: their score on a key without a board is 404
`unknown-board`. The first score in a private preview makes the board with the default settings. To edit or
delete a board, an editor needs publishing access and the game must be free of a moderator's decision to hide it. Titles, order and format apply
immediately. A title change also updates the listing's metadata revision.

- `title`: up to 40 characters of one line (trimmed; no control, format or private-use characters), or null to
  show the key made readable (`best_time` reads "Best time").
- `order`: `descending` (higher wins, the default) or `ascending` (lower wins: times, moves). A player's stored
  best is kept by the order it was submitted under; changing the order doesn't rewrite it.
- `format`: how the integer scores read: `integer` (12,345), `time` (milliseconds: 1:23.456) or `decimal`
  (the score over 10^`decimals`: 12.34), with `decimals` 1 to 4 for `decimal` and 0 otherwise.

- `GET /api/workspaces/{id}/games/{gameId}/boards` (editors: Owners, Admins and Members; anyone else 404) answers
  `[{board, title, order, format, decimals, players, previewPlayers, createdAt}]` by key.
- `PUT .../boards/{board}` with `{title?, order, format, decimals?}` sets a board's settings, making it if it is
  new, and answers it as listed; 409 `board-limit` for a 33rd board.
- `DELETE .../boards/{board}` deletes the board and every score on it (204; 404 when there is none). Players' scores
  on it are refused from then on.
- Both answer 403 `publisher-role-required` for Viewers, 402 `publishing-plan-required` while the workspace may not
  publish and 409 `title-hidden` while a moderator hides the title, as every change in the studio does.

## Player names

Being named is opt-in: without it a player is anonymous, to games (which see only their per-game
`playerId`) and on game pages. With it, games get the player's handle from `getPlayer` and in `leaderboard`
entries, and game pages show the player in each board's top ten. It is the same in every game, so it links
the player's ids across games for anyone who sees both.

- `GET /api/me/player-name` answers `{shown, name}`: `name` is what others see, null for an anonymous player.
- `PUT /api/me/player-name {shown}` answers the same. `true` needs a handle (409 `handle-needed`) and is refused while a
  moderator hides the person (403 `profile-hidden`).
- Nobody sees the name of a hidden person, or of someone with a block between them. Deleting player data makes the player
  anonymous again.

## Achievements

A game has up to 100 achievements, which it unlocks for the player through the game services
(`achievements.unlock(id)`, [SDK setup](engines.md#game-services)). Each is
`{id, name, description, hidden}`: `id` is 1 to 32 letters, digits, `-` and `_`; `name` 1 to 60
characters and `description` (or null) up to 200, each one line (trimmed; no control, format or
private-use characters or runs of spaces); `hidden` keeps it off the game page until the player
unlocks it. Editors' changes take effect immediately for previews and players. Preview
unlocks stay separate from player unlocks.

- `GET /api/workspaces/{id}/games/{gameId}/achievements` returns `{achievements}` to editors.
  Each entry contains `{id, name, description, hidden, players, previewPlayers}` in studio
  order, with separate counts for player and preview unlocks. Other callers get 404.
- `PUT .../achievements {achievements: [{id, name, description?, hidden?}]}` replaces the list,
  in that order (`[]` removes them all), and answers as `GET`. A change is a new metadata
  revision. 403 `publisher-role-required` for Viewers, 402
  `publishing-plan-required` while the workspace may not publish, 409 `game-conflict` when the
  game changed meanwhile. Unlocks of a removed achievement stay, and count again if it comes back.
- `GET /api/games/{gameId}/achievements` (the access of `GET /api/games/{gameId}`, else 404
  `not-found`) answers `{total, unlocked, players, windowDays, hiddenLocked, achievements: [{id,
  name, description, hidden, rate, unlockedAt}]}` from the list players get. `rate` is the share
  of the game's distinct signed-in players in the last `windowDays` (30) UTC days who have
  unlocked it, 0 to 1 with four decimals (null when nobody played in the window), and `players`
  that count. `unlocked` and `unlockedAt` are the caller's own (null when anonymous). A hidden
  achievement the caller hasn't unlocked is left out and counted in `hiddenLocked`. Preview
  unlocks never count.
- Deleting a player's data deletes their unlocks (`achievements` in its answer); deleting a game
  deletes all of its unlocks.

## Plays

Ayrport counts a play when the player redeems a launch ticket on the game's origin. A poem, graphic or track has no launch:
its page says once that it is open (`POST /api/works/{gameId}/opens`, below), and that counts as a play too. Editor
previews do not count. If recording a play fails, Ayrport logs the error and lets the game
continue. Per game and UTC day Ayrport keeps the plays, the signed-in plays and
the distinct signed-in players, and for 31 days which players those were, as a SHA-256 of their
subject (never the subject), so a window's distinct players can be counted; after that only the
day's numbers remain. Anonymous plays count without a player.

- `GET /api/workspaces/{id}/games/{gameId}/stats[?days=n]` (editors: Owners, Admins and Members;
  `n` from 1 to 30, default 30; anyone else 404) answers `{days, daily, plays, signedInPlays, players,
  returningPlayers, allTimePlays, loadTime, playTime, sources, devices, releases, errors}`:
  - `daily` is `[{day, plays, signedInPlays, players}]`, one entry per day oldest first, today (UTC) last, zeros included.
  - `players` is distinct over the window, and `returningPlayers` are those of them who played on more than one of its days.
  - `loadTime` is `{plays, medianMilliseconds, slowestTenthMilliseconds}` (the slowest tenth is the 90th percentile) and
    `playTime` `{plays, medianSeconds, totalSeconds}`, over the plays that reported one, or null when none did.
  - `sources` and `devices` are `[{name, plays}]`, the most plays first and up to 10. The name is null where the play's page
    didn't say.
  - `releases` is `[{releaseId, version, createdAt, plays, medianSeconds, medianLoadMilliseconds, playsWithErrors}]`, the
    newest 10 with plays. A deleted one has no version and no date.
  - `errors` is `[{releaseId, type, file, line, column, plays, lastDay}]`, the 10 in most plays.
- Explore and its daily challenge include [free samples](creator-marketplace.md) from paid titles. A paid title's details, its pictures and its price
  ([`purchase`](workspaces.md#paid-titles)) are for everyone who may see the title. Unlisted artwork is private, even when the
  caller may read the title.
- `POST /api/games/{gameId}/launches/{launchId}/report` is what the player page says about a play, when the game calls
  `Ayrport.game.ready()`, when the page is put away, and at the end. Its body is at most 32 KiB.
  - `source` is how the player came to the title: `here`, `explore`, `embed` (the card on another site), `link` (its address
    alone), or the host of the site that linked to it. `device` is `phone`, `tablet` or `computer`. The first of each counts.
  - `loadMilliseconds` (0 to 600000) is the time from navigating the frame to the game's origin to `ready()`. The first counts.
  - `seconds` (0 to 43200) is how long the game was on the screen so far. The longest counts.
  - `errors` is up to 10 `[{type, file, line, column}]` that are new: where a script failed, never the text of the error. One
    play has up to 10, and only files of its release count.

  It counts while the play's session lasts, and only from the person who launched it (a guest's launch from anyone). The
  answer is 204 whether it counted or not. The launch id is the one in the launch's `contentOrigin` (`g-l<launch id>.`).
  Ayrport keeps a row for each play with these facts and without who played, and deletes it after 31 days.
- `POST /api/works/{gameId}/opens` is what the page of a published poem or graphic says after three seconds, and that of a track
  when its recording starts. Its body is `{source, device}`, as in a report, both optional. The answer is 204 whether it counted
  or not. It doesn't count for a paid title that this person hasn't bought. It has no `loadTime`, `playTime` or `errors`.
- `GET /api/me/recent-games` answers the signed-in player's last 12 games, newest first, as
  `[{game: {id, slug, title, description, media, ...}, lastPlayedAt}]` (the catalog's card), keeping
  only games `GET /api/games/{gameId}` would still show them. A game leaves the list 180 days
  after its last play.

Deleting a player's data removes their recently played games and their place in the daily
players; the days' counts stay.

### Catalog order, plays and likes

`GET /api/games?sort=` orders the catalog, each order newest first on a tie (by first
publication), then by id:

- `popular` (the default): played most this week, that is the last seven UTC days with today: the
  week's distinct signed-in players plus its anonymous plays, which count up to 50 so that no one
  client can buy a place.
- `new`: by when the game was first published to the catalog (a later edit or release doesn't
  move it).
- `updated`: by when its active release was made.
- `top`: by its likes.

Every card (the catalog, "More like this", recent games and the game's page) has `plays`, its
plays of all time, and `likes`. The game's page adds `liked` for a signed-in caller (null
signed out). A like is one per signed-in player and game; deleting a player's data removes their
likes (`likes` in its answer) and with them their part of each count.

## Player data

Saves, preferences, scores, achievements, gamelet progress, bookmarks, collections, comments and play grants belong to
the player, keyed by their subject.

- **Saves** stay listable, readable, exportable and deletable at `/api/me/saves` whatever
  happened to their games: unpublished, hidden, retired, or their publisher's right ended.
  The export is one JSON document, `{exportedAt, saves: [{gameId, gameTitle, slot, revision,
  updatedAt, data}]}`, read from the database row by row and sent once it is complete;
  `?gameId=` narrows it to one game. Deleting a game's saves, or
  all of them, also forgets their recorded save requests, so a retried write can't replay a
  result for a save that is gone.
- **Deleting my data** (`POST /api/me/data/delete {confirm}`, `confirm` being the caller's email
  address in any case, or their subject) runs in one transaction and answers
  `{deleted: {saves, preferences, scores, rooms, playGrants, invitations, launches,
  playHistory, apiKeys, likes, achievements}}`.
  Repeated, it answers zeros. It removes their saves and save requests, preferences, scores,
  achievement unlocks, gamelet progress, bookmarks and collections with their covers, play grants, launches
  and socket tickets, their API keys, their "Recently played"
  (`playHistory` counts its games), their likes, the cards they saw in [Explore](#the-explore-feed), their votes in
  [game jams](#game-jams) and their place in
  the games' daily player counts, their choice to be [named](#player-names), and their presence and
  messages in game rooms. The text of their comments goes too, with the likes on them and the likes
  they gave; each comment stays as a withdrawn one, so other people's replies keep their place.
  It also removes the share invitations they answered and those sent to any address Ayrport has
  seen verified as theirs (the one they confirm with, and those recorded when they accepted a
  share). A room they created stays for
  the others without a creator. It keeps the invitations they sent, without their name. Their subject
  alone, never shown, stays where it records what they did for a workspace: uploads and images they
  added and invitations they withdrew. Reports are in Accounts, and so are workspaces, memberships
  and the account itself.
- **An account deleted at Accounts** is erased the same way
  ([workspaces](workspaces.md#accounts)). Accounts names only the subject, so invitations to the
  person are found by the addresses Ayrport has already seen verified as theirs. The subject is
  kept in `DeletedAccounts` and its signed-in requests answer `403 account-deleted`: that account
  can't come back.

## Game host and bridge

Each launch gets its own content host, `g-l<32-hex launch id>.<GameDelivery:RootDomain>`,
so storage, service workers and Ayrport's own host-only cookies never carry over between games or
launches. A game's script can still set a cookie with `Domain=<RootDomain>`, which every later launch
of any game on that domain receives, unless the root domain is on the Public Suffix List
([self-hosting](self-hosting.md#game-delivery)). Its bootstrap
exchanges the fragment ticket for a host-only, HttpOnly cookie at path `/` and removes the fragment
before loading `index.html`. HTTPS uses `__Host-ayrport-game` with `Secure`, `SameSite=None` and
`Partitioned`, on the app's site or not: a game domain under the app's domain becomes a site of its own
once it is on the Public Suffix List, and browsers pick up the list at different times. On HTTP in
Development, including default Compose, the cookie is `ayrport-game`, with the same attributes on
`*.localhost` and `SameSite=Lax` elsewhere.

The OIDC token stays on the app origin. For every protected file request, including HEAD and
range requests, the API rechecks the owner entitlement and player ACL. It serves files from
the validated release inventory without exposing storage URLs to players.
A player's launch serves the release that was active when it started; an
editor's preview may name any validated release of the game (`?preview=true&release={id}`, 404
for anyone else, outside a preview, or for a release the game doesn't have), so an update can be
tried before it is activated. Either way activating
another release doesn't break a game in progress, while deleting that release (by its publisher
or the retention policy) ends its sessions. Both player sessions and editor previews last two
hours. A file request in the last hour renews the same cookie for two hours from the request,
up to twelve hours after redemption. A launch's file requests, GET and HEAD alike, are rate-limited on its origin:
a burst of 2,000 (the most files a package has), then 10 a second, and 429 beyond that. Once the
session names its launch, each request also counts for the launch's player across all their
launches (an anonymous launch's for its address), before the access recheck: a burst of 10,000
(five launches of the largest package), then 50 a second (five launches at the per-launch
rate), and 429 beyond that. A
ticket redemption (`/__session`) counts for its launch's player (30 a minute; an anonymous
launch's for its address), under a guard of 300 a minute per address. On a game
host only the launch, its session and the game's files exist: the app's own routes, such as `/api`,
`/health`, `/robots.txt` and `/sitemap.xml`, answer 404 there. Service workers are refused. The game's response CSP names
the app origin as the only frame ancestor. By default it uses `connect-src 'self' blob: data:`:
a game may fetch its own files and memory, and nothing else.

**Shared libraries.** When an operator [approves libraries](configuration.md#shared-libraries),
Ayrport adds the shared host's `/_shared/` path to `connect-src` and, if JavaScript is approved,
`script-src`. With redirects enabled, a whole-file GET matching the approved SHA-256 and file type
can return `302` with `Cache-Control: no-store` after normal launch and file checks. The request
must have an absent, `empty` or `script` fetch destination. HEAD, ranges and requests with
`Sec-Fetch-Mode: same-origin` or `navigate` use normal delivery. So do unmatched files and files
whose shared copy the API could not verify or prepare.

The redirect targets `{Scheme}://shared.<RootDomain>[:Port]/_shared/<sha256>/library.wasm`
(`application/wasm`) or `library.js` (`application/javascript`). This public GET/HEAD route
requires no game session. It serves only the exact configured paths with verified content,
refuses query strings and limits requests to 300 per client address per minute per replica.
Responses allow anonymous cross-origin reads (`Access-Control-Allow-Origin: *`,
`Cross-Origin-Resource-Policy: cross-origin`) and carry
`Cache-Control: public, max-age=31536000, immutable` and `Vary: Accept-Encoding`. The redirect and
public download don't count as downloads of the workspace. The game's own copy still counts toward
its release size.

For normal delivery, a whole-file GET or HEAD whose `Accept-Encoding` accepts `br` gets the file's
Brotli copy, when it has one, with `Content-Encoding: br`, the copy's `Content-Length` and the
ETag `"<sha256>-br"`.
Range requests, browsers that don't accept `br`, and a copy local storage has lost get the file as
stored (`"<sha256>"`). Every response for a file with a copy carries `Vary: Accept-Encoding`. A
Godot web export's `index.wasm` (35-40 MB) is sent as about a quarter of that.

Each game-file GET, including an editor preview, counts the bytes it sends (the Brotli copy, the full file or its single
range) against the owning workspace's `monthly_delivery_mb` limit for the current UTC month. HEAD requests count nothing.
Once a workspace has reached its limit, play of its titles pauses until the next month: they leave the public catalog, and
launches and further file GETs receive `429 download-limit`. The workspace's own members go on to twice the limit. A
title's page stays up with `playReturnsAt`, the moment play returns. An existing authorized session can still receive a
shared library redirect. Images, comments, likes, saves, game services, scores, achievements and reports go on. Publisher
entitlement checks still apply. It is a limit, and nobody is charged for more. A visitor who isn't a member also has
[a share of their own](workspaces.md#one-visitors-share): at its end launches and further GETs receive `429 visitor-download-limit`.

The shared packages' `DownloadMeter` counts, as in every app. Servers never pass a limit together, and near it each
response counts exactly. Before that, each server takes up to 8 MiB (and at most a 32nd of the limit) at a time, serves the
next files from it and gives back what is left after 30 quiet seconds or when it stops. So the usage people see can be ahead
of what was sent by that much for each server.

The JS/Godot bridge uses versioned `postMessage` requests with exact origin, frame source, nonce,
method and payload checks. The trusted parent performs save API calls with its own app-origin
bearer. Cloud saving is opt-in: uploading a Godot export does not sync `user://` automatically.
Saves are bounded JSON in PostgreSQL, keyed by `(gameId, subject, slot)` with 1 MiB per slot and
10 slots per game/player. `If-None-Match: *` creates, a quoted ETag in `If-Match` overwrites or
deletes, and stale revisions fail. Creating an occupied slot returns `412` `save-conflict` even
when all ten slots are full, so the game can reload the slot and merge changes. An eleventh
slot returns `409` `save-limit`, and so does a save with which everything the player saved, in all titles, would take up more than
100 MiB in the database. A supplied `requestKey` makes identical PUT retries return
the original revision for seven days. Reusing it for different data or preconditions fails.
The `/api/me/saves` routes use the signed-in subject directly and remain available if the game
is unpublished, the publisher's paid access expires, or a moderator hides the game. They do
not let the player relaunch or write through a game whose play access has ended. The inventory
returns at most 500 most recently updated slots; `/export` returns all slots for that subject.

For the v2 [autosave slot](game-services.md#autosave), the trusted host can retain one interrupted
cloud update per account, game and play or preview mode in IndexedDB. It expires after seven days
and is pruned when the store next opens. Recovery requires a fresh authorized read and an exact
revision match. A deletion, a newer revision, or a first create prevents replay. Guest launches
outside previews may advertise `canAutosaveLocally` independently of cloud access. They get one
browser-only `autosave` slot per game via v2 load, save and delete. It cannot access cloud slots,
other games or an account's pending updates. The frame receives no storage keys.

The [SDK setup guide](engines.md#game-services) and [sample](publishing.md#try-it-with-the-sample-game) show
game-side integration.

## Game services

The bridge gives a game saves, preferences, scores, leaderboards, achievements and multiplayer
through the trusted player host. The app-authenticated `/api/games/{gameId}/services` RPC and single-use-ticket
WebSocket endpoint preserve game/subject isolation. The game never receives account tokens.
Publisher previews have their own scores, achievement unlocks and rooms. Saves and preferences follow
the same player across previews and published releases.
The [game services reference](game-services.md) has the methods, limits, retention, error codes
and client-reported score semantics.

Games report loading progress and readiness with `Ayrport.game.loadingProgress(fraction)` and
`Ayrport.game.ready()`: `type:"lifecycle"` messages (`event` `loading` with `progress` from 0 to 1,
or `ready`), never answered. The player page accepts them under the same origin, frame and nonce
checks as requests, passes progress on only while it rises and before ready, and ready once. The SDK also sends `error` with
`errorType`, `file`, `line` and `column` when a script fails, for the [statistics](#plays).

Preferences use the `loadPreferences` and `updatePreferences` RPC methods and the
`canPreferences` capability. A separate `GamePreferences` table keys a bounded flat
object by game and authenticated subject; releases and publisher preview share it
([limits](game-services.md#player-preferences)). The host and API recheck identity and
access; preference keys never select a game or user. A guest's settings (`canPreferencesLocally`)
stay in the trusted player's browser storage, one flat object per game beside the guest autosave,
with the same limits and answers. They never reach the API.

## The Explore feed

`GET /api/explore?limit=8&cursor=…` returns `{items,nextCursor}`, for guests too: public titles of every
kind that the instance lists, shuffled. The kinds take turns, so one with few titles is seen as well as one with many.
These choose what is in it and in which order. The web app sends what the person chose in
[their settings](playing.md#choose-what-explore-shows):

| Parameter | Values |
|---|---|
| `kinds` | Some of `game`, `story`, `poem`, `image` and `track`, with commas. One that the instance doesn't list adds nothing. All of them without it |
| `sort` | `random` (the default), `trending`, `experimental` or `personalized` |
| `includeMature` | `true` for [titles with mature themes](#mature-themes) too |
| `following` | `true` for only the titles of people and Teams that the person follows. Empty for a guest |
| `hide` | Some of `seen` and `won`, with commas: the cards that the person saw, and the challenges that they won. Nothing for a guest |

- Omit the cursor on the first request. Pass the opaque next cursor unchanged until it is null, and keep the other parameters the
  same across pages. Request again without a cursor for a new shuffle.
- What the person sees, wins and likes counts from the next shuffle on, so the order stays while they read it.
- A page may be empty and have a continuation when publishers are offline.
- A malformed cursor, an unknown kind, `sort` or `hide`, or a limit outside 1–20 is a 400.

Every order is a weighted draw: a title with twice the weight comes before another twice as often. Of five cards of a kind, about one
is drawn as in `random`.

| `sort` | The weight |
|---|---|
| `random` | The same for all |
| `trending` | Grows with the square of the title's score: the likes of the last seven days, the signed-in players of the last seven whole days, each counted once, and the guests' plays on those days, up to 50 |
| `experimental` | Up to five times as much for a new title, down to about 2.5 times after 14 days, and less the higher the score |
| `personalized` | Grows with the square of how well the title suits the person, and a little with the score. It suits them when its labels are those of titles they liked, saved, played or won, rare labels counting more, and when they follow its maker. Titles they know already get no advantage. The same as `trending` for a guest and until the titles they know and the makers they follow are three together |

`PUT /api/explore/seen/{cardId}` marks a card as seen by the signed-in person (204; 90 a minute). The ID is its `gameletId`, or its
`gameId` if that is null. The web app sends it after a second on screen, and only for people who leave out what they've seen.
It is kept for 180 days. `DELETE /api/explore/seen` forgets all of the person's (204).

What a card shows depends on its `kind`: one [gamelet](#gamelets) of a game, one approved [excerpt](#story-excerpts) of a
story, or a whole poem, graphics post or track, whose content is in `GET /api/works/{gameId}`. A game or a story comes
again in a shuffle until all its gamelets or excerpts were shown.

Every card carries `kind`, `gameId`, `revisionId`, `slug`, `title`, `gameTitle`, `gameSlug`, `objective`,
`durationSeconds`, `cover` (a media image or null), `counts` (plays, likes and comments on the title) and `liked`. Also:

| Kind | Fields |
|---|---|
| `game`, `story` | `gameletId`, `entry`, `discussionEnabled` |
| `game`, `story` with mature themes | `requiresAcknowledgement: true` until the person confirms the notes: the card then has only the title's name and `contentNotes` |
| `game` | `achievementId`, `completed` |
| `poem`, `image`, `track` | `author`, and null for `gameletId` and `entry`. `revisionId` is the release |

For direct links, `GET /api/games/{gameId}/gamelets`, `GET /api/stories/{gameId}/excerpts` and
`GET /api/works/{gameId}/cards` return the cards of one public title as an array. A title that isn't public is a 404.

`GET /api/explore/daily` returns `{day,challenge}`: the UTC date, and the one gamelet that everybody gets on that day, or
null while no game has one. It is the first of that day's own random shuffle, so it only changes during the day when its
game goes offline or a new one comes before it. It never has mature themes.

## Gamelets

A gamelet is a short interactive scene on one game. It has versions of its own and shares the
parent's visibility, plan, download limit, discussion and likes. Publishing a gamelet never
replaces the full game. Only a published Public parent with a validated active release and serving
rights can appear in [Explore](#the-explore-feed). Private, Team and People games can stage and preview drafts.
See [Gamelets](gamelets.md) for the runtime and a publishing example. A card never carries
executable HTML. Use the game's own `/like` endpoint and its discussion to interact.

### Gamelet publishing

Relative to `/api/workspaces/{workspaceId}/games/{gameId}/gamelets`. Use the Studio session or
a [personal API key](#api-keys) for that workspace. The caller must be an editor.

| Operation | Request | Response |
|---|---|---|
| Read | GET the collection | 200 with `{limit,items,releaseId,declarations}` for the active validated release. Each item has id, gameId, slug, stateToken, activeRevisionId and revisions (newest first) |
| Write | POST the collection with `{entry:"project",slug,releaseId}` | 201 with the saved item, private until enabled |
| Write | POST `/{id}/revisions` with `{entry:"project",stateToken,releaseId}` | 201 with the updated item for the existing slug |
| Write and Publish | PUT `/{id}/publication` with `{stateToken,revisionId}` | 200 with the updated item. An explicit null revision disables the gamelet |
| Interactive Studio only | DELETE `/{id}?stateToken=…` | 204. Retires the gamelet, releases the slot and removes its revisions |

Only a declared challenge can be staged, enabled or previewed. The workspace API takes every
field from the verified package manifest. It rejects separate HTML and metadata overrides.
A revision exposes id, entry, available, title, objective, durationSeconds, optional achievementId,
sha256 and createdAt.
Its digest is SHA-256 over UTF-8 lines joined by LF, in order `ayrport:project:v1`, slug, title,
objective, durationSeconds in decimal, and achievementId or the empty string. Use the canonical
text returned in declarations. Reposting the latest declaration returns the existing revision.

Availability requires the same slug and digest in the active release. An incompatible release
takes a challenge offline without deleting the selection or progress. An exact match on rollback
makes it available again. Retired slugs stay reserved.

- 409 `gamelet-limit` after 20 gamelets including drafts. 409 `gamelet-conflict` for stale state,
  a changed release, a conflicting slug or enabling without a published Public parent.

### Story excerpts

A [story](story-publications.md) can offer up to 20 excerpts from its active web release. Use
`/api/workspaces/{workspaceId}/stories/{gameId}/excerpts` with the same verbs, scopes and review
steps as the table above. Stage `{"entry":"excerpt","slug":"blue-window","releaseId":"…"}`. For
a revision, replace the slug with the current state token. The server reads the route, title,
duration, suitability and content notes from the declaration. An editor can preview a draft
before the parent goes live. Each new release needs fresh approval, even for an unchanged slug.
`available` indicates a matching revision. `blockedReason` explains a publication restriction.
Publish only individually reviewed revisions. For a batch, retain each success, refresh state
and retry only failed items. Withdrawing an excerpt keeps its slot.

- 409 `excerpt-limit` when all 20 slots are occupied, including drafts.
- 409 `excerpt-conflict` for stale state or a changed release, slug, audience or advisory.

Approved excerpts of a public story are in [Explore](#the-explore-feed). One with mature themes needs a story that is
[`mature`](#mature-themes) too, whose notice comes first. An excerpt has no reward, progress or completion service.

Use `POST /api/stories/{gameId}/excerpts/{gameletId}/launch` with `{revisionId,preview:false}`
and the same iframe isolation as a gamelet. A workspace editor can use `preview:true`. Only
launch the visible card. The one-use ticket opens the reviewed package with fragment fields
`ayrport_excerpt`, `excerpt_origin` and `excerpt_nonce`. Check the source frame, exact origin,
channel `ayrport.excerpt.v1`, slug and nonce on every message. Use `hello` then `initialize`
with paused, muted and reduced-motion flags, followed by `ready` and `started`. The host may
pause, resume, mute, restart or dispose. On `finished`, hold for the reader's next action.

Launch the full reader with `POST /api/stories/{gameId}/launch` and an empty body. Editor previews
use `?preview=true` and an optional validated `release` ID. Keep preview bookmarks in memory only.
For Continue, pass both `excerpt={gameletId}` and `revision={revisionId}` as query parameters.
An editor can combine these with preview for a draft on the active release. The server checks access,
release and revision at launch and again at ticket redemption. The full reader resolves the
approved `ayrport_continue={slug}` fragment against its own excerpt declarations. Protect
the existing bookmark until the reader explicitly adopts the new position. If a sample
disappears, offer the accessible parent or return to Explore.

The isolated bootstrap normally stores the bridge origin and nonce in session storage.
When the browser denies that storage, a successfully redeemed story can instead receive
the two fields `ayrport_origin` and `ayrport_nonce` together in the launch fragment.
Custom readers should validate both fields, initialize the bridge, clear the fragment with
`history.replaceState` and check the exact source, origin and nonce on every message.
Reject extra fields or duplicate keys. Never copy the launch ticket or session cookie
into a URL. File access always requires the launch session cookie.

### Playing a gamelet

The Ayrport player calls `POST /api/games/{gameId}/gamelets/{gameletId}/launch` with
`{revisionId,preview:false}` for a public, active revision. An editor may set `preview:true`
for a draft, including with a Read key for that workspace. The response carries `launchId`,
`embedUrl`, `contentOrigin`, `bridgeNonce`, `expiresAt`, `canSave`, `entry`, `slug`, `releaseId` and
`packageBytes` (the uncompressed `index.pck` length if present). Keep the ticket in
the URL fragment. Append the app origin and bridge nonce as `ayrport_origin` and
`ayrport_nonce` fragment fields. Embed in an iframe with `sandbox="allow-scripts allow-same-origin"`
and `referrerpolicy="no-referrer"` on the returned per-launch game origin.

The bootstrap redeems the ticket once within one minute, then opens the document with a separate
HTTP-only session cookie. An attempt lasts up to 30 minutes. Project gamelets use the validated
release's ordinary isolated file delivery, with `ayrport_gamelet` set to the authorized slug in
the fragment. A release change revokes the attempt. No full-game launch, play count, save token
or game services session is created. Every private response remains uncached.

For eligible connections, the player can request `ayrport_prefetch=1` in the bootstrap fragment.
The trusted bootstrap can fetch up to 20 MiB of `index.pck` into a single-use memory buffer and
transfer it to the player with the `warmed` event. It waits for `activate` before loading any game
document. The activated project may request the buffer once with `package` and receive a `package`
reply containing `payload.bytes` (ArrayBuffer or null). Always support a normal download when no
buffer is available. Prefetch consumes ordinary delivery quota and cannot confer progress.

The player may activate the next gamelet before its card is on screen. It then sends `initialize` with
`paused:true` and `muted:true`, and `mute` and `resume` once the card is there, up to ten minutes later.
Between the two the frame may not be drawn. The player counts a round and records a win only from the
moment the card is on screen. A gamelet that reported `audioState` while it waited has 2.5 seconds to
answer the `mute` with another one, or the player launches it anew.

Exchange messages of shape `{type:'ayrport.gamelet.v1',event,nonce,payload}` only with the exact
other window and origin. Verify the nonce on every message. The [gamelets guide](gamelets.md#host-protocol)
lists the events in both directions. The outcomes of `result` and `completed` are
`{outcome:'won'}`, `{outcome:'lost'}` and `{outcome:'timeout'}`.

A gamelet with an end animation may report `result` first, using the same outcome payload.
Send it as soon as the outcome is decided, then send a matching `completed` when the
animation finishes or the player skips it. The host accepts the first valid outcome after `ready` and ignores duplicates or conflicting
outcomes for that round. A document that only sends `completed` still works.

The host starts recording an eligible win on the first report. Swiping away does not
cancel the request. During the animation, playback and sound continue, the player can
swipe to another card, and ordinary pause and mute commands still apply. The host ends
the round on `completed` or after five seconds of active playback following `result`,
whichever comes first. Pausing the game, opening a menu or discussion, or hiding the
page suspends that clock and delays automatic navigation. Replaying or leaving the card
cancels the old clock. Guest play and Studio previews never record progress.

For a win with `canSave:true`, the signed-in player sends `{"outcome":"won"}` to
`POST /api/games/{gameId}/gamelets/{gameletId}/launches/{launchId}/complete`. The response
carries `gameId`, `gameletId`, `completed`, `firstWin` and `achievementId` (only a newly granted
award, otherwise null). Only the player who received that revision can record progress while
it remains active. Wins are client-reported. The server selects any award from the published
revision and parent definitions. A repeat win never grants another award for that challenge.
`GET /api/games/{gameId}/gamelets/progress` returns `{gameId,completedIds,total}` across active
challenges for the signed-in player. Guests, previews and API keys cannot record wins.

### Winning a gamelet from the full game

A game can offer the same declared challenges from its own menu. On a win during ordinary play,
send `{protocol:'ayrport.bridge',version:2,type:'lifecycle',event:'gameletWon',slug,nonce}`
to the verified Ayrport parent origin. Use the full-game bridge nonce and the exact declared
slug. The host checks the frame, origin, message shape and nonce. This event has no reply.
Explore uses the separate `ayrport.gamelet.v1` protocol above.

For a signed-in player, the trusted host sends `{"outcome":"won"}` to
`POST /api/games/{gameId}/launches/{launchId}/gamelets/{slug}/complete` using the ordinary
game launch ID. The response has the same fields as a win from Explore. Both entry points share
one completion per player and gamelet, including the one-time award. The server requires the
same player and a live, redeemed, non-preview session that was served the full, metered
`index.html`. HEAD, range requests and package prefetch do not qualify. The delivered release
must still be active and validated, and the public game's published gamelet must still match its
declaration. Ineligible launches or challenges return 404. Reporting a win does not consume
delivery quota or start another play.
