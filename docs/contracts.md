---
title: Ayrport implementation contracts
description: "The contracts between Ayrport's parts and with the works it plays: files, their check, delivery, services and player data."
---

These are the contracts between Ayrport's parts and with the works it plays, as built. What a file has to be, and what a work and its
player say to each other, is in the [Ayrport format](https://ayrport.org/format/). How workspaces, roles and publishing rights work, and what Ayrport asks Accounts, are in
[workspaces.md](workspaces.md); every setting is in [configuration.md](configuration.md).

Common tasks: [make requests with an API key](#api-keys) · [find a route](#api-families) ·
[send an `.ayr` file](#ayr-files-and-their-check) ·
[understand a refused upload](#upload-failure-reasons) · [delete a player's data](#player-data)

## Ownership and entitlement

- `WorkRecord.WorkspaceId` is the sole publishing owner. Changes read the title first and check
  a path workspace ID only for consistency. Membership and entitlement are checked against that
  stored owner.
- `WorkAccess.CanPublish` needs an active, unexpired owner entitlement and a matching
  Owner/Admin/Member. Viewer cannot publish. `PaidThrough` is exclusive, so equality with current
  time is expired.
- `WorkAccess.CanPlay` requires a validated release that no moderator has hidden, active owner
  entitlement, publication where applicable, and the chosen audience. Team Viewers may play Team
  titles. A named-person grant binds a stable subject. Anyone can play a published public or unlisted title,
  subject to the same checks of validation, hiding, entitlement and delivery.
- `AccountsWorkspaceAccess` answers `IWorkspaceDirectory`, `IWorkspaceMemberships` and
  `IWorkspaceEntitlements` from Accounts, with a client-credentials token, and fails closed when
  Accounts is unavailable. Its durable `serving_lost` event feed is consumed with a PostgreSQL
  cursor and atomically takes titles offline. Request-time access still rechecks current state.
- People grants bind a stable subject. Editors share by email with an invitation link: nothing
  looks the address up, so the answer is the same whether or not it has an account, and whoever
  signs in with that verified address and opens the link gets the grant (single use, seven days,
  only the token's SHA-256 stored). A share lists its address and never the person's subject;
  editors revoke shares by an opaque id. Rules and codes:
  [workspaces.md](workspaces.md#sharing-with-people).

## Authorization and isolation invariants

- Anonymous play is limited to published public and unlisted titles. Only current workspace editors can
  preview a validated version. `Operator:Subjects` opens hidden titles, never a private preview, and
  chooses the titles of [the first page](#the-first-page) unless that is delegated.
- A moderator's decision to hide a title and a lost publishing right override every audience. `PaidThrough == now`
  is expired. An answer from Accounts is never cached as a lasting grant, and restoring a
  publishing right never republishes titles by itself. The one bounded reuse of a check is a live
  socket of a room: a successful access and room check covers it for at most 5 seconds
  (`WorkRealtimeRelay.MembershipRecheck`), so a lost right, a removal or a hidden title ends it at
  its first event no more than 5 seconds after the change. Every HTTP request is still checked. Two lists
  of what is public may be older: visitors without an account share the first page of
  [collections](catalog.md#the-same-from-the-api) for 30 seconds, and everybody the sitemap for ten minutes. What they link to is checked
  when it is opened.
- The app keeps its OIDC token in its own origin and sends it only to `/api` there. A work runs in
  a sandboxed iframe on its own origin, with its own CSP and permissions headers, no app token and
  a [session of its own](#the-host-of-a-work). A state-changing `/api` request a browser marks
  `Sec-Fetch-Site: cross-site` or `same-site` is 403 `cross-site-request` unless its `Origin` is
  the app's; the origins of works can be same-site with the app. Never set an
  authentication cookie for a parent domain that they share. A cache in front of protected
  files must authorize every hit. Only the operator can approve specific public
  [shared libraries](configuration.md#shared-libraries) for reuse outside a launch.
- A browser that already loaded a work keeps those bytes. "Offline" means the next launch,
  file, catalog and save request is refused once the owner's publishing right has ended.
- Uploads are data, not builds: they never start a source build, a deploy or a workflow. A work
  keeps the license that its file names.

## Assistant connections

[The connector contract](agents.md#server-contract) covers OAuth discovery, the workspace-scoped
MCP server, uploads and authorization. The hosts of works never serve these endpoints. The
connector can open a public player link or a Studio preview link. It never issues a launch ticket.

### Upload links

A save tool that misses files returns a link, `{App:PublicUrl}/send#{key}`. The key works for an hour, on these two routes only, and takes
the files of one draft, or pictures for the page of one title, in the name of the person who connected the assistant. Send it as `X-Upload-Link`. Any origin may call them, because
the box in a chat has an origin of its own. No cookie or token is read.

| Request | Answer |
|---|---|
| `GET /api/upload-links` | `{kind, title, artwork, state, problem, endsAt, files: [{kind, role, description, received}]}`. A file's `kind` is `picture`, or `build` for an `.ayr` file. With `artwork` the files are pictures for the page, and each has a `role`: `logo`, `illustration` or `screenshot`. `state` is `Waiting` for files, `Checking` pictures, `Uploaded` for a file that the processor has, or `Failed` with a `problem` |
| `POST /api/upload-links/files/{index}` | The same, after it took the raw body as the file at that place in `files`, counted from 0. A file that has arrived already is a 409 |

A key that never was one, or has ended, is a 404 `upload-link-ended`. It ends after an hour, when the version is made or the last picture for a page
came, and when the assistant asks for a new one for the same title before a file came. A title can have a link for a version and one for its
page at the same time. The limits and checks are those of the Studio's uploads. The person's
role and the workspace's publishing right are asked again for each file. A link can't replace a file, read the workspace or publish. A plan whose files never
came is deleted a day after its link was made.

## .ayr files and their check

A maker sends one `.ayr` file. What it may hold, and every limit, is in the [format](https://ayrport.org/format/). Its contents list, `ayr.json`, is the
listing of the title: name, description, credits, license, content notes, languages, inputs, how to play, boards, achievements,
chapters and previews. Ayrport stores the list with each version and has no other place for these. To change them, send another version.

| Request | |
|---|---|
| `POST /api/workspaces/{id}/uploads[?work={workId}[&draft={revision}]]` | The file as the body, with `Content-Type: application/vnd.ayrport.ayr+zip`. 202 `{id, status, bytes}` |
| `GET /api/workspaces/{id}/uploads/{uploadId}` | `{id, status, bytes, workId, releaseId, version, fingerprint, errorCode, errorPlace, errorRule, detail}`. `status` is `Pending`, `Processing`, `Ready` or `Failed` |
| `POST /api/workspaces/{id}/upload-parts` | A part of up to 8 MiB as `application/octet-stream`: `{partId, bytes, sha256}` |
| `POST /api/workspaces/{id}/upload-parts/complete[?work={workId}[&draft={revision}]]` | `{partIds, sha256}` in the order of the file, with the SHA-256 of the whole. The same answer as an upload |

**Which title it is.** The `id` in the file says that. In one workspace, a file with an `id` that is there already is a new version of that title, and any
other makes a new private title. With `work`, the file has to belong to that title. Exactly the same file again answers the version that is there, and
another file with a version that is there is refused. With `draft`, the file was packed from the title's [draft](#drafts) of that revision: a 409 `draft-conflict` when there is
another one meanwhile. The draft then starts from the new version.

**Who checks it.** The API stores the file and never unpacks it. With `Processing:Mode=job` the worker creates one restricted processor Job for each file, with two
signed URLs: one to read the file and one to write what it found. With `Processing:Mode=local` (Development only) it is a child process with an empty
environment. The processor checks the file against the rules of the format and answers with a TAR: the files of the work, or a refusal alone.
The worker compares every path, size and SHA-256 with the contents list that it reads itself, and only then commits the version. No check makes a work trusted. It
always runs on [an origin of its own](#the-host-of-a-work).

**What is kept.** The files of the work, each under its path, and the file as it came, for its editors. The part `source/` is never delivered. The
worker deletes the Job and the uploaded file once the result is recorded. A sweep every minute repeats a deletion that failed, and Kubernetes removes a
finished Job after 5 minutes regardless. A temporary failure of storage or Accounts leaves the upload for the next pass.

A new version changes nothing for players. Activate it, and [publish](#publication) the title if it isn't.

### Upload failure reasons

A refused file is an upload with `status` `Failed` and one of a fixed set of `errorCode`s. The
processor never reports text of its own: when it refuses a file its output is a single
`rejection.json` (`{"code":"<code>","rule":"<rule>","place":"<place>"}`, at most 4 KiB, beside nothing else), and the
trusted worker records the code only if it is one of the first five below, otherwise `invalid-package`. `rule` is the
rule of the Ayrport format that the file breaks, such as `LIST-4`: anything of another form is dropped. `place` is the path in
the file, or the place in its contents list, that the code is about. It is untrusted text: the worker keeps up to
200 characters and replaces those that can't be seen. Output
that is neither a rejection nor exactly the files of the contents list is `invalid-package` too. The upload has `errorPlace` and
`errorRule` when they are known, and its `detail` says what to change, in the API's own words (`PackageRejections.Explain`). The
studio shows it, and links the publishing guide's section named after the code
(`<Links:documentation>publishing/#<code>`).

The [publishing guide](publishing.md#if-the-upload-fails) explains every code:

- [`package-refused`](publishing.md#package-refused)
- [`package-damaged`](publishing.md#package-damaged)
- [`package-other-format`](publishing.md#package-other-format)
- [`package-too-large`](publishing.md#package-too-large)
- [`package-private-file`](publishing.md#package-private-file)
- [`package-other-work`](publishing.md#package-other-work)
- [`package-remix`](publishing.md#package-remix)
- [`package-version-exists`](publishing.md#package-version-exists)
- [`invalid-package`](publishing.md#invalid-package)
- [`processing-failed`](publishing.md#processing-failed)
- [`retained-quota-exceeded`](publishing.md#retained-quota-exceeded)
- [`title-limit`](publishing.md#title-limit)
- [`publishing-ended`](publishing.md#publishing-ended)
- [`upload-expired`](publishing.md#upload-expired)
- [`work-retired`](publishing.md#work-retired)

After verification, and before the release is committed, the trusted worker makes a Brotli copy of
each release file that could shrink: at least 1 KiB and not an already-compressed format (images,
audio, video, archives, WOFF fonts, KTX2/Basis textures). It compresses only verified bytes and
never decodes anything a publisher sent. A copy is kept only when it saves at least a tenth of the
file; `ReleaseFiles.BrotliBytes` records its size. Files up to 1 MiB use quality 11 while the
release has spent less than 8 MiB on it, everything else quality 5, so a large Godot export takes
seconds. Copies live beside the release (`Storage:Root/encoded/<release>/br/<path>` locally,
`encoded/<release>/br/<path>` in the release bucket), go with it, and don't count against
`retained_bytes_mb`. [Shared library delivery](configuration.md#shared-libraries) can still compress matching files.

Workspace limits come with the publishing right, under the keys `games` (titles of any kind), `published_games`,
`upload_bytes_mb`, `retained_bytes_mb` and `monthly_delivery_mb`
([workspaces.md](workspaces.md#limits)). Checks of the number of titles are serialized in PostgreSQL. What a workspace keeps is the files of
its versions, their `source/` parts, renditions of pictures, drafts with their files and private assets. Each commit checks the total under the
workspace's quota lock.

An editor can delete a version that isn't active. It is gone at once, and a background worker deletes its files before their bytes are free again. If the Studio
[draft](#drafts) still names it as its base, the answer is 409 `draft-needs-version`: save the project without that reference or remove the
draft first. A version of a hidden title can't be deleted (409 `title-hidden`).

## Retention

No build or upload is deleted automatically unless an operator sets a period (`Retention:*Days`,
[configuration](configuration.md#retention)): versions of titles whose publishing right ended,
versions of hidden titles, versions that aren't active, and uploads that never finished. A period counts from the later of entering the state and the period first
being set, so the studio always gives the full period's notice. The inactive-release period
starts when a release becomes inactive, or on creation if it was never activated. Inactive-release
cleanup skips the active version, any version still referenced as a draft's base, and the newest version of a title
that has no active one. Removing a reference does not restart the clock. Draft references do not prevent erasure or removal after
a moderation action or the loss of publishing rights.

| Route | Who | Answer |
|---|---|---|
| `GET /api/workspaces/{id}/works/{workId}/retention` | Owner, Admin, Member; no publishing right needed | `{builds: {reason: 'publishing-ended' \| 'hidden', since, removeAt} \| null, releases: [{releaseId, inactiveSince, removeAt}]}`, only for periods that are set and while the title has versions; `no-store` |
| `POST /api/workspaces/{id}/works/{workId}/releases/{releaseId}/downloads` | Owner, Admin, Member; also after a lapse and while hidden; never a remix or a deleted title | [A download](#downloads) of that version as it was uploaded, with its `source/` part |

A retention pass runs hourly on one
replica at a time, removes storage first and file and image rows after, is idempotent, and logs its
counts. The titles of a [deleted workspace](workspaces.md#a-deleted-workspace) don't wait for a period.

## Studio media

[Manual assets](artifacts.md#editing-and-recovering-a-project) belong to a private project.
A version serves only its own files. The [pictures of the page](media.md) are separate, except the cover, which comes from the file.
Pictures and voices that an AI model makes are [requests to it](artifact-api.md#pictures-and-voices).

### Studio media problems

| Status | Code | Recovery |
|---|---|---|
| 409 | `asset-conflict` | Reload the asset and compare its current version before saving again. |
| 409 | `asset-in-use` | Check which title or saved version still uses the asset. Remove those references before deleting it. |
| 409 | `asset-limit-reached` | This workspace has reached 2,000 versions. Remove an unused asset before adding another. |
| 503 | `asset-unavailable` | Private storage is unavailable. Keep the local file and try later. |

## Community remix grants

The interactive Studio uses these routes. API keys and connected assistants cannot accept
grants. A release is checked against current delivery rules, publication state and owner
access when offered and copied.

- `GET /api/remixes` returns an array of eligible offers, newest first. Each page checks
  up to 24 candidates. If the response includes `X-Ayrport-Next-Cursor`, pass its value
  as `?cursor=…` to check older offers, even when the array is empty.
  `GET /api/remixes/{grantId}` reviews a specific offer. Both routes return public
  metadata, permitted components, terms and credit.
- At `/api/workspaces/{workspaceId}/works/{workId}/remix`, GET as the owner to review
  the names of the files that a copy gets (`files`) and any active offer ID. POST `releaseId`, `digest`, `termsVersion`,
  `terms`, `credit` and `rightsConfirmed: true`. Only a version without a source part whose files are all text, but for the cover, can be offered. On 409 `remix-changed`,
  review the current version and terms and check for an existing grant before retrying. DELETE with `?grantId={grantId}` to withdraw.
- `POST /api/workspaces/{workspaceId}/remixes` accepts `grantId`, `digest`, `termsVersion`,
  `accepted: true`, a UUID `requestId`, `title` and optional `slug`. The server derives the
  content from the exact approved version under lock. The copy is another work: it gets an `id` of its own and version `1.0.0`, names the original
  in `basedOn` and has none of its rights. No submitted project or payment
  setting is accepted. The workspace quota lock and existing creation receipt protect
  retries. A committed copy returns the same title when retried by that editor.
- The copy retains its private grant record and public `remixCredit`. Its people write in its draft and make versions of it in Studio. An upload to it
  has to name that draft (`?draft=`). Nobody can download a version of it or open one again, neither in Studio nor through the API. Pricing, tips,
  support links, downloads, new grants and model requests remain restricted even after withdrawal or disabling new grants.
- Permanent retirement clears a title’s offers and its own acceptance. A different title’s
  acceptance keeps the IDs of the parties, release, terms, credit, digest, components and
  time until that title is retired. Administration exposes only the title relationship,
  public credit and hold status to an authorized operator.

## Drafts

Each title has at most one editable project. The [multimedia API](artifact-api.md) describes
capability discovery, optimistic saves, builds, private test leases and activation. The API calls every title a work, whatever it is. A public category is never a
permission or a separate data format.

A project is `{"files":[…]}`: an `.ayr` file, unpacked. Each file has its `path` in that file and either `text` or the lowercase `sha256` of a
stored file. `ayr.json` is the contents list, and `source/` has what the work was made from. Two paths can't differ only by their case. Names that the format forbids or that belong
to keys and tools are refused. Store each new binary under `PUT .../draft/files/{sha256}` before saving a reference. A file can be at most 64 MiB.
Ask first which ones the server lacks: `POST .../draft/files` with `{"files":["<sha256>", …]}` answers `{"missing":[…]}` and takes the others from the title's own
versions or from the [shared libraries](configuration.md#shared-libraries). It never says that another title has a file: that one is missing too.
The project with its texts must fit 2 MiB. Keep each draft to at most 1,000 files.
See [editing and recovery](artifacts.md#editing-and-recovering-a-project).

A `draft-conflict` means the base changed. Fetch and compare before saving. Never replace
a collaborator's draft by silently retrying. Keep unreleased source, pending files and
one-use test URLs private.

The server never packs a project. Studio does that with the format's packer (`@jagveerllc/ayrport-file`) in the browser and sends [the file](#ayr-files-and-their-check) with the `draft` that it
packed. A script does the same with `ayrport pack`. To edit a version, open its file: `POST .../releases/{releaseId}/downloads` answers where it is.

| Status | Code | Recovery |
| --- | --- | --- |
| 402 | `storage-quota-exceeded` | Reduce retained storage or review workspace limits |
| 409 | `draft-files-missing` | Check every referenced blob before submitting the draft |
| 429 | `build-busy` | The builders are busy, the person has a build running (also one that they no longer wait for), or used 20 minutes of building within an hour. `detail` says which. Try again later |
| 422 | `build-failed` | `detail` says what the builder found. Correct the source, or build it locally |

### Builds

What makes the work of a source part is in `kind` of `source/source.json`: `godot`, or `ayrport.org:vite` for a web project in TypeScript. Any other kind, or none, means that the
files are what plays. `POST .../builds/compile` sends `ayr.json`, the cover, other files that `ayr.json` names and `source/` to the [build gateway](../deploy/artifact-builds/README.md),
and answers a ZIP with what goes beside them. Studio keeps in the member `ayrport.org:build` of `source/source.json` which files the last build made and what the
source was then.

### AI in Studio

Only a person who may edit the title can ask, in the app. An API key gets 403 `insufficient-scope`. The
[requests and their answers](artifact-api.md#ask-the-ai-model) are in the API guide. These come at once:

| Status | Code | Recovery |
| --- | --- | --- |
| 400 | `invalid-request` | Say what you want in up to 4,000 characters, without keys or passwords, and name a model that people can choose |
| 402 | `feature-not-included` | The workspace's plan has no AI. `links.upgrade` leads to the plans |
| 409 | `draft-conflict` | The draft changed. Load it again, and ask about what is there now |
| 404 | `feature-disabled` | The installation has no model that draws, or none that reads aloud |
| 409 | `ask-running` | The model works on another request for this title, or on three for this person. Wait, or stop one |
| 429 | `rate-limited` | Too many requests this minute |

What goes wrong later is in the `code` and the `note` of an ask that is `Failed`. The draft is as it was:

| Code | Meaning |
| --- | --- |
| `usage-limit` | The workspace's usage is used up. What the page shows leads to where it gets more |
| `usage-forbidden`, `product-not-included` | The person's role can't use what is charged, or Accounts' catalog has no Ayrport for this workspace |
| `usage-rejected` | Accounts doesn't know the meter. Whoever runs the installation [adds it](configuration.md#ai-in-studio) |
| `invalid-request` | The model declined, its answer couldn't be used, twice, or a picture isn't fit for everybody. Try once more, ask in other words, or about less |
| `storage-quota-exceeded` | The workspace has no room for the file. Make some, and ask again |
| `rate-limited` | Too many requests today, or the provider's quota is used up |
| `accounts-unavailable`, `usage-unavailable`, `unavailable` | Accounts or the model didn't answer. Try again |
| `stopped` | A person stopped it |
| `interrupted` | The server restarted while it worked. Try again |
| `failed` | A mistake of Ayrport's own, which is in its log |

## API families

| Route | Contract |
|---|---|
| `GET /api/config` | Anonymous: what the web page needs before it starts. `{app, signIn, account, customization, bugReports, textOnlyBugReports, supportAnswersBugReports, settings}`: the version, where to sign in, the account center's address, the instance's [name, look, links and menus](shared-settings.md), whether somebody takes bug reports, whether to omit screenshots, logs and page details, whether Support answers them, and the features, kinds and limits that are on. Nothing secret |
| `GET /api/api-keys/current` | The [personal API key](#api-keys)'s workspace ID |
| `GET /api/workspaces` | The caller's workspaces (`id`, `externalId`, `slug`, `name`, `kind`, `role`, `canPublish`, `paidThrough`, `entitlements`), from Accounts. `externalId` repeats `id`, and `entitlements` is always `included` with no features or limits: the pages every app shares read both |
| `GET /api/workspaces/{id}/works[?q=&state=&audience=&page=&cursor=&limit=]` | The workspace's titles for its editors, last changed first: `{items, nextCursor, total}`, 50 to a page or up to 100 with `limit`. `total` counts those on all pages. `page` is the number of a page, from 1, and its answer has no `nextCursor`. To read all titles, follow `cursor` instead: a title that is added meanwhile moves no other to another page. `q` finds words in the title and the slug, and a title by the `id` in its file. `state` is `Draft`, `Published`, `Offline` (it [went offline with the plan](workspaces.md#publishing-rights) and can return) or `Hidden` (by a moderator), and `audience` is `Private`, `People`, `Team`, `Unlisted` or `Public`. `hasVersion` is true once a version passed the check, active or not yet |
| `POST /api/workspaces/{id}/works` | Create a private title with `title` and an optional `description` and `slug`. Requires publishing access |
| `GET /api/workspaces/{id}/usage` | Editor-only counts: `works`, `publishedWorks`, `offlineWorks` that went offline with the plan and can return, retained bytes, delivered bytes this UTC month, current limits, paid-through, and `hidden` while a moderator has hidden everything the workspace makes public |
| `GET\|PUT /api/workspaces/{id}/works/{workId}` | The title for its editors, and what isn't in its file: audience, [labels](labels.md#label-a-title), support link, price and download ([below](#a-title-in-studio)) |
| `POST /api/workspaces/{id}/uploads`, `GET .../uploads/{uploadId}` | [Send an `.ayr` file](#ayr-files-and-their-check), and follow its check |
| `GET/POST .../media`, `GET/PATCH/DELETE .../media/{mediaId}`, `PUT .../media/order` | [Pictures of the page](media.md#api) besides the cover |
| `GET /api/works/{workId}/media/{mediaId}/{rendition}`, `GET .../media/{mediaId}/{rendition}` | WebP bytes (the access of `GET /api/works/{workId}` for players), or [SVG](media.md#svg-graphics) for the `full` rendition of a drawing. `HEAD` returns the same headers without the bytes. |
| `GET .../releases`, `DELETE .../releases/{releaseId}`, `PUT .../active-release` | The checked versions, the newest first: `{id, createdAt, version, fingerprint, sha256, bytes, packageBytes, source, title, description, date, changes, content, file}`. `bytes` is what the files weigh, `packageBytes` the download, `source` whether it has a `source/` part, and `file` what [players see](#the-page-of-a-title). Delete one that isn't active, or activate one with `{releaseId, stateToken}` (409 `title-hidden` while a moderator hides the title) |
| `POST .../releases/{releaseId}/downloads`, `GET .../retention` | [A version as a file](#downloads) for its editors; the retention notice ([above](#retention)) |
| `GET .../stats[?days=30]` | The title's plays for its editors over the last 1 to 30 UTC days ([below](#plays)) |
| `GET .../boards[?release=]`, `DELETE .../boards/{board}/scores` | The boards of [a version](#the-version-that-an-editor-reads) with how many players they have; empty one ([below](#scoreboards)) |
| `GET .../achievements[?release=]` | The achievements of [a version](#the-version-that-an-editor-reads), with how many players and testers unlocked them ([below](#achievements)) |
| `PUT .../publication` | [Publish the active version](#publication) to the chosen audience, or unpublish. Requires an editor. Publishing also requires plan access, available quota and a title that isn't hidden |
| `POST /api/workspaces/{id}/works/return` | Publishes again every title that [went offline with the plan](workspaces.md#publishing-rights) (`state=Offline` in the list above), until a limit refuses one. Answers `{restored, offline}` |
| `POST .../delete` | Owners and Admins delete the title for good, confirming with its slug as `confirm` ([workspaces.md](workspaces.md#deleting-a-game)) |
| `GET .../people`, `DELETE .../people/{shareId}` | Named-person play grants, listed and revoked by an opaque id |
| `GET\|POST .../people/invitations`, `DELETE .../people/invitations/{invitationId}`, `POST .../{invitationId}/renew` | Invitations to play, for an email address (emails the link and answers it, once); withdraw; make an expired one work again |
| `GET /api/share-invitations`, `POST /api/share-invitations/{invitationId}/accept`, `.../decline`, `.../ask` | Share invitations to the caller's verified email; accept with the link's token (play access), decline, or ask for a new one after it expired |
| `GET /api/me/shares` | The titles shared with the caller, by title: `{workId, workTitle, language, sharedBy, expiresAt}` each. Only published ones |
| `POST /api/reports` | Routes a `title`, `comment` or `collection` report to Administration when configured for that kind, otherwise to Accounts. The request contains `{kind, id, category, reason?}`. `category` is `spam`, `harassment`, `unsafe`, `illegal`, `copyright`, `impersonation`, `malware` or `other`, and `other` needs a reason, which has up to 1,000 characters. 204; 404 for what the person can't see. See [moderation](workspaces.md#moderation) |
| `GET /api/works` | Public catalog, 24 a page: `{items, nextCursor}`. Send `nextCursor` back as `cursor` for the next page, with the same filters; it is null on the last one. `sort` is one of the [catalog's orders](#catalog-order-plays-and-likes), `q` [searches](#catalog-search) in up to 100 characters, `label` keeps those with a [label](labels.md#filter-by-labels), `touch=true` those that take touch, and `controller=true` those played with a gamepad. `category` keeps one category, and `following=true` the titles of people and Teams that the person follows. `featured=true` keeps those [chosen for the first page](#the-first-page) |
| `GET /api/works/{workId}`, `GET /api/makers/{handle}/works/{slug}` | [The page of a title](#the-page-of-a-title), by its ID or by its address. Use `?preview=true` for an editor preview |
| `GET /api/workspaces/{workspaceId}/team-works` | Titles published to the team, including for viewers, the newest first: `{items, nextCursor}`. `q`, `label`, `category`, `touch` and `controller` filter them as in the catalog |
| `GET /api/works/{workId}/similar` | "More like this", with the access of `GET /api/works/{workId}`: up to 6 other titles of the catalog that share one of its [labels](labels.md) of the first type that it has, popular this week first, as cards (`[]` for a title without labels) |
| `PUT\|DELETE /api/works/{workId}/featured` | When selection is local, an operator chooses a title [for the first page](#the-first-page), or takes it out (204, both idempotent, 404 for other people, 409 `not-featurable`) |
| `PUT\|DELETE /api/works/{workId}/like` | A signed-in player likes the title or takes the like back (both idempotent), with the access of `GET /api/works/{workId}` (404 otherwise, 401 `sign-in-required` signed out; 30 a minute): `{liked, likes}` |
| `GET /api/works/{workId}/scores` | The title's boards for its page, with the access of `GET /api/works/{workId}`: `[{board, title, order, format, decimals, players, topScore, myScore, myRank, top: [{rank, player, score, mine}]}]` in the order of the file, only those with scores. `topScore` is the best by the board's order, `top` its ten best with the `player` as a [profile](#people) (null: [no name](#names-in-a-title)), with the caller's own best and rank (ties share a rank; null when they have no score or aren't signed in) and `mine` on their own entry. Scores of tests are never in it ([below](#scoreboards)) |
| `GET /api/works/{workId}/achievements` | The title's achievements for its page, with the access of `GET /api/works/{workId}`: unlock rates among recent players and the caller's own unlocks; hidden ones only once unlocked ([below](#achievements)) |
| `PUT /api/works/{workId}/name`, `DELETE /api/me/names` | Whether a title gets the signed-in person's name ([below](#names-in-a-title)) |
| `POST /api/works/{workId}/launch` | [Start a title](#start-a-title), a chapter, a preview or a maker's test |
| `POST /api/works/{workId}/services` | [What a title asks for](#services-of-a-title): saves, settings, scores, achievements, the person's name and rooms |
| `POST /api/works/{workId}/downloads`, `GET /api/downloads/{token}`, `GET /api/works/{workId}/license` | [Keep a title as a file](#downloads), and read the license in it |
| `POST /api/works/{workId}/launches/{launchId}/report` | What the player page says about a play: load time, time played, where the player came from, device and script errors ([below](#plays)) |
| `GET /api/me/saves`, `GET /api/me/saves/export[?workId=]` | Signed-in player's save inventory and JSON export (every save, or one title's), whether the title can still be opened or not |
| `GET /api/me/saves/{workId}/{slot}`, `DELETE .../{slot}?revision={n}` | Read or delete one of the player's own saves; delete names the revision that was read (409 `conflict` when there is a newer one) |
| `DELETE /api/me/saves/{workId}`, `DELETE /api/me/saves` | Delete every slot of one title, or of all (idempotent) |
| `GET /api/me/recent-works` | What the signed-in player played last and may still open ([below](#plays)) |
| `GET /api/notifications`, `GET .../count`, `POST .../seen`, `POST .../read` | What happened that is about the caller ([below](#notifications)) |
| `GET /api/jams`, `GET /api/jams/{id}` | Game jams, and one with its entries ([below](#game-jams)) |
| `POST /api/me/data/delete` | Delete the caller's [player data](#player-data) after they repeat their email address or subject. |

What a person may not know about answers 404, for its page and its files alike. Plan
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

`GET /api/makers/{maker}/works?q=&label=&category=&cursor=` has the titles of one of them, the newest first as `{items, nextCursor}`, and `GET /api/collections?maker={id}` their collections.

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

### The page of a title

`GET /api/works/{workId}` answers what a card has, and more. Everything but the title's address, labels and numbers is what the active version says about itself.

- **On cards too** (`GET /api/works`, `GET /api/me/recent-works` and the other lists): `id`, `slug`, `title`, `description`, `language` (what these two are
  written in), `media`, `labels`, `action`, `categories`, `creators` (up to three names), `content` (`{audience, notes}`), `layout`, `inputs`, `color` (null for
  none), `maker` (a [profile](#people)), `releasedAt` (when the active version was made), `plays`, `likes` and, where it applies, `purchase`, `tip` and
  `remixCredit`.
- **Only on the page:** `tags`, `liked`, `public`, `download` (this person can [keep the file](#downloads)), `showsName` ([names](#names-in-a-title)), `supportUrl`
  (null for none), `playReturnsAt`, `featured` and `file`.
- **`file`** has the members of `ayr.json` as they are, and only those that the file has: `id`, `version`, `language`, `translations`, `creators`, `copyright`, `license`, `cover`
  (its `alt`), `date`, `changes`, `homepage`, `basedOn`, `action`, `categories`, `content`, `accessibility`, `display`, `requires`, `uses` and `chapters`. Ayrport adds the
  `fingerprint` and the `bytes` of the download. It never says where a file of the work is. `license.text` is the address of the license's text, as `text/plain`.
- **`file.files`** sums up what `ayr.json` says about single files, and is there only when it says something. `byAi` counts the ones that an AI model made
  (`digitalSourceType` is `trainedAlgorithmicMedia`), and `partlyByAi` the ones that have something in them that one made: `{picture: 5, sound: 1}`, with `picture`, `sound`, `film`,
  `game` (the pack of a Godot game), `page`, `text` (JSON too), `code`, `font` and `other`. `credits` has the files that are somebody else's, together where the same is said about them: `{files, creators, copyright, license, origins}`.
  `files` counts them in the same way, and `origins` has up to 20 addresses that they were taken from. After 50 credits, `more` says how many are left out.

All of it is the maker's text: show it as such, and never as HTML.

The address of a page is `/u/{handle}/{slug}`. A title's slug never changes, also when a new version has another name, and a handle that the maker had before leads to
the page too. `/artifacts/{id}` leads there for good.

### A title in Studio

`GET /api/workspaces/{id}/works/{workId}` is the title for its editors, with its `stateToken`. `PUT` to the same URL changes what isn't in the file. It takes the `stateToken`
and any of these, and what is missing or null stays:

- `audience`: who can open it: `Private`, `People`, `Team`, `Unlisted` or `Public`.
- `labels`: every [label](labels.md#label-a-title) of the title.
- `supportUrl`: the maker's own page for tips or a shop, a full `https` address of up to 500 characters with a public
  host name and no port, name or password. Empty takes it away. It is stored in its normal form, with the host name in ASCII.
- `download`: whether people [may keep the file](#downloads). Off at first. A title for sale and a remix can't have it.
- `paid` with `price`, in US cents: what the title costs, or the tip that a free one offers. For an owner of the workspace, in the app.

A `stateToken` is good for one state of the title. An older one is 409 `work-conflict`: read the title again and compare before you repeat the change. While a
moderator hides the title, every change is 409 `title-hidden`.

A change holds at once, also for a title that is public. A published title stays published when its audience changes, and only Private takes it offline. Unlisted and
Public need a workspace with a handle. Team in a Personal workspace is 400 `team-required`. A file that says `unknown` about its audience can't
become public (409 `audience-unknown`): the maker says in the file whether it is for everyone or for adults.

### Mature themes

A title is for adults when `content.audience` in its file is `mature`. `GET /api/works` leaves these out, and `includeMature=true` lists them too.
Until someone chooses to see such a title, its card and its own page hold only its name and `content.notes`, with
`requiresAcknowledgement: true`, and a launch answers 404. `POST /api/works/{workId}/acknowledge` with
`{"notes": ["…"]}`, exactly the list from `content`, records the choice: 204 and a cookie for this browser session and this person,
or 404 when the notes are other ones now. Changed notes ask again, also for a launch that is
already open. The choice gives no access and is no check of someone's age.

[Explore](#the-explore-feed) shows them only with `includeMature=true`. The first page's rows, similar titles, link previews and
embeds never show a mature title.

### The first page

An [operator](workspaces.md#operators) chooses titles with `PUT /api/works/{workId}/featured` and takes them out with `DELETE`. Only
a public title with a picture, without mature themes and not hidden, can be chosen (409 `not-featurable`).
`GET /api/works?featured=true` lists the chosen ones that the catalog would show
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

### What moderators see of a title

Administration's list of titles names the version that is active in its `status` column: its number and ID, the fingerprint, whom it is for and which previews are
shown. A featured title that nobody can see now has no such line, and can still be taken out. Its revision protects a choice against a change of the title.

A report about a preview is about its title. With copies of reports on, the copy has the same line, the texts of the title's page and its first pictures, and never a file of the work, its
contents list or a project. The version of a report covers the active version and the settings of the title: when they differ now, compare before you decide. Hiding a
title hides its previews and ends open sessions, and showing it again brings back what its maker had left on.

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
| `GET /resources/jam-entries` with `jam-entries.read` | Shows jam title, title ID and time of entry. Keep the item ID and revision opaque |
| `POST /resources/jam-entries/actions/remove` with `jam-entries.remove` | Remove that entry and its votes |

An action body can be up to 32 KiB. Omit `values` for operations without a form. Use a new request ID for each
change and the same ID and payload for retries. Read again on a stale revision.

An [operator](workspaces.md#operators) runs a jam: a theme, a time to make a title for it, and a time to vote. `phase` follows from
its three dates: `upcoming` before `startsAt`, `open` before `endsAt`, `voting` before `votingEndsAt`, and then `over`.

- `GET /api/jams` answers `{items, canManage}` for anyone: up to 100 jams, the one that starts last first, each `{id, title, theme,
  description, startsAt, endsAt, votingEndsAt, phase, entries}`. `entries` counts those that are public now. `theme` is null
  until the jam starts, except for operators, who have `canManage`.
- `GET /api/jams/{id}` answers `{jam, canManage, entries, enterable, votesLeft}`. An entry is `{work, mine, voted, votes}`, with the
  catalog's card, and only what the catalog would show now is in it. `mine` says that the caller belongs to its workspace. `votes`
  is null until the jam is over; then the entries with the most votes come first, and until then the order changes every day.
  `enterable` is what the caller can enter while the jam is open.
- `PUT /api/jams/{id}/entries/{workId}` enters a title in place of its workspace's earlier entry, for an editor of it. The jam has to be
  `open` (409 `jam-phase`), and the title public and added after the jam started (409 `not-enterable`). A jam takes 200 entries (409
  `jam-full`). `DELETE` takes it out at any time, with its votes, for an editor or an operator.
- `PUT /api/jams/{id}/votes/{workId}` votes for an entry during `voting` (409 `jam-phase`), and `DELETE` takes the vote back. Each
  signed-in person has 3 votes (409 `no-votes-left`), and none for a title of their own workspaces (409 `own-entry`). Nobody sees who
  voted for what.
- `POST /api/jams`, `PUT /api/jams/{id}` and `DELETE /api/jams/{id}` are for operators (404 for anyone else), with `{title, theme,
  description, startsAt, endsAt, votingEndsAt}`. The dates can change at any time. Deleting a jam deletes its entries and votes, never
  the titles.

All of these answer 204 except the reads, `POST` (201) and an operator's `PUT` (200), which answer the jam.

### Catalog search

`GET /api/works?q=harbor` finds words, and `GET /api/works?category=picture` keeps one of the format's categories. A title with several
is in each of them, and once in a list. Another filter or order needs a new sequence of cursors. All of it is about the active version.
See the [catalog guide](catalog.md#the-same-from-the-api) for related endpoints.

### Public pages

A link that someone posts shows the title, text and picture of the page it opens, because the web server puts them into
the page it sends. It asks `GET /api/pages/makers/{handle}/{slug}`, `.../titles/{id}`, `.../collections/{id}`, `.../jams/{id}` or `.../profiles/{handle}`, which answer HTML elements for
the page's `head` with every value escaped, and 404 for what a visitor without an account can't open. A title with
mature themes keeps the site's own head. An unlisted title or collection can still show a picture and text
when someone shares the link. Its head includes `noindex`. The [static body and structured data](#public-title-previews)
are available only for listed titles.

`GET /api/pages/titles/{id}/card` is a small page that any site may frame. It shows the same title, text and picture, with
a link that opens the title here. It has no script, and answers 404 with a card that says so for a title that has no
head above, or an unlisted one. The app's own pages and works that run still refuse to be framed by other sites.
The card endpoint uses the catalog's rate limit.

`/sitemap.xml` lists up to 50,000 public titles and collections in total, most recently updated first.
The API caches the result for ten minutes. Changing the query string does not refresh it.
`/robots.txt` keeps search engines away from pages that start a title, because each start uses the maker's
traffic, and from people's own pages. With [`publicAccess` or `discovery`](configuration.md#what-people-can-do-here) off it keeps
them away from everything.

The head and preview endpoints and `/sitemap.xml` share one limit for everybody, with a burst of
600 requests and a refill of 60 per second. If a head request exceeds the limit, the page keeps
the site's own head. The limit does not apply to `/robots.txt`.

### Public title previews

The canonical address of a listed title is `/u/{handle}/{slug}`, in its head, in the sitemap and in `/artifacts/{id}` too. The page that plays it is `/u/{handle}/{slug}/open`.
Reading a page never starts the title, and never shows a draft or a private test.

The head has JSON-LD for the kind of work. Before the app starts, nginx can also include
`GET /api/pages/makers/{handle}/{slug}/preview`, or `.../titles/{id}/preview`. This is static HTML for a listed title, with a description,
its cover, how to play it and public pictures, and links to other public titles.
Browsers that run scripts don't show it, and the app replaces it. When it fails, the page is the app alone.
Unlisted, private and restricted titles never have it, not even for their maker.

### Publication

`PUT .../publication` with `{"published": true, "stateToken": "…"}` publishes the active version for the chosen audience. The token is the one that the
[title](#a-title-in-studio) had when the editor looked at it. When it is missing or old, the answer is 409 `work-conflict`: show the version and the audience as they are now before
you try again. Taking a title offline works without a token in the app, and an API key always needs one.

Activating another version of a published title gives it to everybody who starts the title from then on. Who plays already goes on with theirs.

### Tests

A maker can [start any version](#start-a-title) before it is active, for everybody in the workspace who may edit. A test has the person's own saves and settings of the title, and
scores, achievements and rooms apart from the players'. The [private test of a draft](artifact-api.md#private-tests) and previews have no saves at all.

A title that a [moderator hides](workspaces.md#moderation) can't be played or changed until they show it again, and then is as it was.

### The version that an editor reads

`release` is the ID of any checked version of the title. With it, an editor sees the boards, the achievements and the previews that a version has before anybody else gets it.
Without it they are those of the active version, or of the newest while none is active, and the lists are empty for a title without a version. For a version of another title, or one
that was deleted, the answer is 404 `release-not-found`.

### API keys

Connections using [MCP project tools](agents.md#private-studio-projects) need explicit
`ayrport.project` and `ayrport.write` permissions in addition to `ayrport.read`.
Neither a write grant by itself nor access to an exported package authorizes source access.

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
| `ayrport.read` | `GET /api/works` (public catalog), `GET team-works`, `GET usage`, `GET uploads/{uploadId}`, `GET works`, `GET works/{workId}` and its `stats` and `releases` |
| `ayrport.read` | Under `works/{workId}/` use `GET media`, `GET media/{mediaId}`, `GET` or `HEAD media/{mediaId}/{rendition}`, `GET boards` and `GET achievements` |
| `ayrport.write` | `POST uploads`, `POST upload-parts`, `POST upload-parts/complete`, `POST works`, `PUT works/{workId}` |
| `ayrport.read` | `GET works/{workId}/previews`, and `GET /api/makers/{maker}/works` |
| `ayrport.write` | Under `works/{workId}/` use `POST media`, `PATCH` or `DELETE media/{mediaId}`, `PUT media/order` and `PUT previews/{preview}` |
| `ayrport.publish` | `PUT works/{workId}/active-release` and `PUT works/{workId}/publication` |
| `ayrport.read` | `GET /api/collections`, `GET /api/collections/{id}` and `GET` or `HEAD` of its cover, with a key of a Personal workspace |
| `ayrport.write` | `PUT /api/collections/{id}`, and `PUT` or `DELETE` at its `/cover`, for a private collection, with a key of a Personal workspace. A shared one also needs `ayrport.publish` |

[Collections](catalog.md#curate-a-collection) belong to a person, not to a workspace. A key made in a Team's workspace
gets `403 insufficient-scope` for them. With a key of their Personal workspace, a script sees and saves the collections of
the key's owner. Only the owner can delete one, in the app.

Studio operations still require an editor. Changing the audience or a title that is published requires both Write and Publish, and so do changes to its
[pictures](media.md#api) and [previews](#previews). A key without a scope it needs gets `403 insufficient-scope`.

Supply the title's current `stateToken` for changes, activation, publishing and taking offline, and read and review it again after a conflict. API keys cannot manage
members, credentials, prices or player data, start or download a title, empty a board, delete titles or collections, or report anything.

## Scoreboards

A board is a list of players' best scores. Which boards a title has, their names, their order and how a score reads say `boards` in its file. Players send scores with
[`scores.submit`](game-services.md), and a score for a board that the file doesn't have is `not-found`.

- A player has one score on a board, their best. A worse one never replaces it. A score is a whole number up to 1,000,000,000,000 either way, and it is
  what the player's browser says: nobody checked it.
- `order` is `highest` or `lowest`, and `format` is `number`, with `decimals` for how many of its digits are after the point, or `time`, in milliseconds.
- Scores belong to the `id` of a board. When a new version leaves a board out, its scores stay, and are there again when a later one has it.
- `GET /api/workspaces/{id}/works/{workId}/boards` answers editors `[{board, title, order, format, decimals, players, testPlayers}]` in the order of the file.
- `DELETE .../boards/{board}/scores` removes every score on it, of players and of tests (204). It needs publishing access, and is 409 `title-hidden` while a moderator hides the title.

## Names in a title

Nobody is named in a title before they say yes, and a yes for one title is none for the next. With it, that title gets the person's handle from
`person.get` and in `scores.top`, and its page shows them in each board's top ten.

- `PUT /api/works/{workId}/name` with `{"shown": true}`, or `false`, is the person's answer, and says it back. `true` needs a handle (409 `handle-needed`) and is refused while a
  moderator hides the person (403 `profile-hidden`).
- `DELETE /api/me/names` takes every yes back (204).
- `showsName` on the title's page is what the person chose, and null when nobody asked them or the title has no use for a name.
- Nobody sees the name of a hidden person, or of someone with a block between them. Deleting player data forgets every choice.

## Achievements

Which achievements a title has says `achievements` in its file: `id`, `title`, `description` and `hidden`. The title unlocks one with
[`achievements.unlock`](game-services.md), once for each person. `hidden` keeps it off the page until the person has it. Unlocks of tests are apart from the players'.

- `GET /api/workspaces/{id}/works/{workId}/achievements` answers editors `[{id, title, description, hidden, players, testPlayers}]` in the order of the file.
- `GET /api/works/{workId}/achievements` (the access of `GET /api/works/{workId}`, else 404) answers `{total, unlocked, players, windowDays, hiddenLocked,
  achievements: [{id, title, description, hidden, rate, unlockedAt}]}`. `rate` is the share of the title's distinct signed-in players in the last `windowDays` (30) UTC days who have
  unlocked it, 0 to 1 with four decimals (null when nobody played in the window), and `players`
  that count. `unlocked` and `unlockedAt` are the caller's own (null when signed out). A hidden
  achievement that the caller doesn't have is left out and counted in `hiddenLocked`.
- When a new version leaves an achievement out, its unlocks stay, and count again when a later one has it.
- Deleting a player's data deletes their unlocks (`achievements` in its answer), and deleting a title deletes all of its.

## Plays

Ayrport counts a play when the frame of a whole title trades its ticket.
Tests and previews do not count. If recording a play fails, Ayrport logs the error and lets the title
continue. Per title and UTC day Ayrport keeps the plays, the signed-in plays and
the distinct signed-in players, and for 31 days which players those were, as a SHA-256 of their
subject (never the subject), so a window's distinct players can be counted; after that only the
day's numbers remain. Anonymous plays count without a player.

- `GET /api/workspaces/{id}/works/{workId}/stats[?days=n]` (editors: Owners, Admins and Members;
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
- `POST /api/works/{workId}/launches/{launchId}/report` is what the player page says about a play, when the title says
  `ready`, when the page is put away, and at the end. Its body is at most 32 KiB.
  - `source` is how the player came to the title: `here`, `explore`, `embed` (the card on another site), `link` (its address
    alone), or the host of the site that linked to it. `device` is `phone`, `tablet` or `computer`. The first of each counts.
  - `loadMilliseconds` (0 to 600000) is the time from navigating the frame to the title's origin to `ready`. The first counts.
  - `seconds` (0 to 43200) is how long the title was on the screen so far. The longest counts.
  - `errors` is up to 10 `[{type, file, line, column}]` that are new: where a script failed, never the text of the error. One
    play has up to 10, and only files of its release count.

  It counts while the play's session lasts, and only from the person who launched it (a guest's launch from anyone). The
  answer is 204 whether it counted or not. The ID is the `launchId` of the [start](#start-a-title).
  Ayrport keeps a row for each play with these facts and without who played, and deletes it after 31 days.

- `GET /api/me/recent-works` answers the signed-in player's last 12 titles, newest first, as
  `[{work: {id, slug, title, description, media, ...}, lastPlayedAt}]` (the catalog's card), keeping
  only those that `GET /api/works/{workId}` would still show them. A title leaves the list 180 days
  after its last play.

Deleting a player's data removes their recently played titles and their place in the daily
players; the days' counts stay.

### Catalog order, plays and likes

`GET /api/works?sort=` orders the catalog, each order newest first on a tie (by first
publication), then by id:

- `popular` (the default): played most this week, that is the last seven UTC days with today: the
  week's distinct signed-in players plus its anonymous plays, which count up to 50 so that no one
  client can buy a place.
- `new`: by when the title was first published to the catalog (a later edit or release doesn't
  move it).
- `updated`: by when its active release was made.
- `top`: by its likes.

Every card (the catalog, "More like this", recent titles and the title's page) has `plays`, its
plays of all time, and `likes`. The title's page adds `liked` for a signed-in caller (null
signed out). A like is one per signed-in player and title; deleting a player's data removes their
likes (`likes` in its answer) and with them their part of each count.

## Player data

Saves, settings, scores, achievements, won challenges, bookmarks, collections, comments and play grants belong to
the player, keyed by their subject.

- **Saves** stay listable, readable, exportable and deletable at `/api/me/saves` whatever
  happened to their titles: unpublished, hidden, deleted, or their publisher's right ended.
  The export is one JSON document, `{exportedAt, saves: [{workId, workTitle, slot, revision,
  updatedAt, data}]}`, read from the database row by row and sent once it is complete;
  `?workId=` narrows it to one title.
- **Deleting my data** (`POST /api/me/data/delete {confirm}`, `confirm` being the caller's email
  address in any case, or their subject) runs in one transaction and answers
  `{deleted: {saves, settings, scores, rooms, playGrants, invitations, launches,
  playHistory, apiKeys, likes, achievements}}`.
  Repeated, it answers zeros. It removes their saves, settings, scores,
  achievement unlocks, won challenges, bookmarks and collections with their covers, play grants, launches
  and socket tickets, their API keys, their "Recently played"
  (`playHistory` counts its titles), their likes, the cards they saw in [Explore](#the-explore-feed), their votes in
  [game jams](#game-jams) and their place in
  the titles' daily player counts, their choices to be [named](#names-in-a-title), their downloads that are under way, and their presence and
  messages in rooms. The text of their comments goes too, with the likes on them and the likes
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

## The host of a work

Every start gets a host of its own, `g-l<32-hex launch id>.<WorkDelivery:RootDomain>`, and the private test of a draft one that begins with `t-`,
so storage never carries over between works or starts. When a start is over, the browser is told to forget all that it keeps for its host.

**The way in.** Four addresses there are Ayrport's own, in `/__ayr/<key>/`, a folder with another random name for each start:

| Address | What it does |
|---|---|
| `open` | The first page. It takes the ticket out of the address, trades it for the session and tells the app ([the frame](#the-frame-of-a-title)) |
| `session` | `POST` with `{ "ticket": "…" }` answers `{ "session": "…" }` and sets the cookie |
| `worker.js` | A service worker for the whole host. It adds the header `Ayrport-Session` to whatever the work asks for, and sends no cookies |
| `close` | An empty page with `Clear-Site-Data: "storage"`, for the end |

The worker is why a work starts in a browser that refuses cookies in a frame of another site. Where there is none, the session's cookie does its work: host-only and
HttpOnly, at path `/`. HTTPS uses `__Host-ayrport-work` with `Secure`, `SameSite=None` and
`Partitioned`, on the app's site or not. On HTTP in
Development, including default Compose, the cookie is `ayrport-work`, with the same attributes on
`*.localhost` and `SameSite=Lax` elsewhere. A browser that has neither gets the code `browser-storage`.

**Before it.** A work's script can set a cookie with `Domain=<RootDomain>`. So each start begins on a host that all have in common, `start.<RootDomain>`, with the page
`/__ayr/clean-<version>`: it takes such cookies away and says `{ "ayrport": "clean" }`. Browsers keep it for a year, and its address changes with its content.
Where works have a site of their own, a start begins without any cookie on it: `open` also has `Clear-Site-Data: "cookies"` there.

**What is there.** The files of the version, each at its exact path and with the type of the contents list, and nothing else: no `ayr.json`, no `source/`, no list of a folder, no
packed file, and none of the app's own addresses. A work may have a file such as `api/levels.json`. For a preview that lists `files`, only these are there.
A page that isn't in a frame, a service worker other than Ayrport's and everything but GET and HEAD is a 404.

**Who may have it.** For every request, including HEAD and ranges, the API checks again that the person may open the title and that its owner may publish.
A session keeps the version that it began with, so another active version doesn't break it, and deleting its version ends it. Hiding the title ends it too, and
turning a preview off ends that preview. A session lasts two
hours. A request in the last hour renews it for two hours,
up to twelve hours after it began.

**Limits.** A start's requests are limited on its origin:
a burst of 2,000 (the most files that a work has), then 10 a second, and 429 beyond that. Once the
session names its start, each request also counts for that person across all their
starts (a guest's for their address), before the access check: a burst of 10,000,
then 50 a second, and 429 beyond that. A
ticket (`session`) counts for its person (30 a minute, and as many previews as [may be started](#start-a-title); a guest's for their
address), under a guard of 300 a minute per address.

**What a work can reach.** The Content-Security-Policy of its files is that of the [format's players](https://ayrport.org/format/): its own files and what it has in memory, no other host,
and only the app may frame it. Every answer on
the host, a refusal too, has a policy and `Connection-Allowlist: (response-origin)`, with which Chrome
and Edge (152 and later) hold every connection to that origin.

**Shared libraries.** A game has its engine in its own file, so that it plays everywhere, and each visitor needs the engine only once. When an operator [approves libraries](configuration.md#shared-libraries),
Ayrport adds the shared host's `/_shared/` path to `connect-src`, to `Connection-Allowlist` (which
then also allows redirects) and, if JavaScript is approved, to `script-src`. With redirects enabled,
a whole-file GET matching the approved SHA-256 and file type can return `302` with
`Cache-Control: no-store` after normal launch and file checks. The request must have an absent,
`empty` or `script` fetch destination. Ayrport's worker gets 204 with the address in `Ayrport-At` instead, and leads the page there. HEAD, ranges and requests with `Sec-Fetch-Mode: same-origin`
or `navigate` use normal delivery. So do unmatched files and files whose shared copy the API could
not verify or prepare. The test of a draft follows the same rules, but only a version can make the shared copy, because nobody has checked a draft.

The redirect targets `{Scheme}://shared.<RootDomain>[:Port]/_shared/<sha256>/library.wasm`
(`application/wasm`) or `library.js` (`application/javascript`). This public GET/HEAD route
requires no session. It serves only the exact configured paths with verified content,
refuses query strings and limits requests to 300 per client address per minute per replica.
Responses allow anonymous cross-origin reads (`Access-Control-Allow-Origin: *`,
`Cross-Origin-Resource-Policy: cross-origin`) and carry
`Cache-Control: public, max-age=31536000, immutable` and `Vary: Accept-Encoding`. The redirect and
public download don't count as downloads of the workspace. The work's own copy still counts toward
what the workspace keeps.

For normal delivery, a whole-file GET or HEAD whose `Accept-Encoding` accepts `br` gets the file's
Brotli copy, when it has one, with `Content-Encoding: br`, the copy's `Content-Length` and the
ETag `"<sha256>-br"`.
Range requests, browsers that don't accept `br`, and a copy local storage has lost get the file as
stored (`"<sha256>"`). Every response for a file with a copy carries `Vary: Accept-Encoding`. A
Godot web export's `index.wasm` (35-40 MB) is sent as about a quarter of that.

Each GET of a file, a maker's test included, counts the bytes it sends (the Brotli copy, the full file or its single
range) against the owning workspace's `monthly_delivery_mb` limit for the current UTC month. HEAD requests count nothing.
Once a workspace has reached its limit, play of its titles pauses until the next month: they leave the public catalog, and
launches and further file GETs receive `429 download-limit`. The workspace's own members go on to twice the limit. A
title's page stays up with `playReturnsAt`, the moment play returns. An existing authorized session can still receive a
shared library redirect. Images, comments, likes, saves, rooms, scores, achievements and reports go on. Publisher
entitlement checks still apply. It is a limit, and nobody is charged for more. A visitor who isn't a member also has
[a share of their own](workspaces.md#one-visitors-share): at its end launches and further GETs receive `429 visitor-download-limit`.

The shared packages' `DownloadMeter` counts, as in every app. Servers never pass a limit together, and near it each
response counts exactly. Before that, each server takes up to 8 MiB (and at most a 32nd of the limit) at a time, serves the
next files from it and gives back what is left after 30 quiet seconds or when it stops. So the usage people see can be ahead
of what was sent by that much for each server.

## Downloads

`POST /api/works/{workId}/downloads` prepares the active version as a file to keep, for whoever may play the title, when its maker turned that on. A title for sale and a
remix have none (404). The answer is `{address, name, bytes, expiresAt}`: put `address` into a link. It needs no sign-in, because a browser that saves a file sends
none, and works for ten minutes, for this one version, also in ranges. Every request checks the right to the title again and counts for the
workspace's downloads.

The file has no `source/` part. That changes neither its contents list nor its fingerprint, and it is the same work for every player. Editors download any version
as it was uploaded, with its source, at `POST /api/workspaces/{id}/works/{workId}/releases/{releaseId}/downloads`. They need no publishing right for it, and
get it also while a moderator hides the title.

`GET /api/works/{workId}/license` is the text of the license in the file, as `text/plain`, for whoever sees the title's page.

## Start a title

`POST /api/works/{workId}/launch` starts the whole title with `{}`, or a part of it:

| Body | |
|---|---|
| `{ "chapter": "two" }` | Begins at a chapter, or at the start when the version has none of this name |
| `{ "preview": "five-lights" }` | A preview, for everybody |
| `{ "preview": "five-lights", "ahead": true }` | Loaded before the person gets there: it counts only from `…/launches/{launchId}/shown` on |
| `{ "test": true, "release": "…" }` | A maker's own test of any version, also of a chapter or a preview |

The answer has `launchId`, `releaseId`, `clean`, `address`, `origin`, `expiresAt`, `entry`, `chapter`, `bytes`, `canSave` (somebody is signed in, and it is no preview), `preview` and `contents`: what the player has to
know of `ayr.json`. `address` works once, until `expiresAt`. Problems: `not-found` (404), `purchase-required` (402, with its `url`), `release-changed` (409), the download limits (429) and
`delivery-unavailable` (503).

## The frame of a title

The web app is the player: it follows the [format's rules for players](https://ayrport.org/format/), with the format's own library for the
messages. The page that plays a title and the cards of Explore use the same code (`spa/ayrport/src/app/core/work/`).

1. The app asks for a [launch](#start-a-title) and checks that its `origin` isn't the app's own.
2. The frame goes to `clean`, the [page before every start](#the-host-of-a-work), and goes on when it says `{ "ayrport": "clean" }` or nothing for a second.
3. The frame goes to `address`, a page of Ayrport's at the title's new origin. It trades the ticket for the session and says
   `{ "ayrport": "open" }` to the app, or `{ "ayrport": "refused", "code": "…" }`. Nothing of the title runs before that.
4. The app makes its side of the messages and leads the frame to `entry`. The page there greets the player, or shows as it is.
5. After the title, a hidden frame opens `close` beside `address`.

```html
<iframe sandbox="allow-scripts allow-same-origin allow-forms allow-pointer-lock"
  allow="autoplay *; fullscreen *; gamepad *; picture-in-picture 'none'" referrerpolicy="no-referrer"></iframe>
```

- **The frame has no `src`.** Every step in it is a `location.replace`, so that none is a step in the person's history. Without `src` a right needs a
  name, and Firefox takes only `*` there.
- **Every message is checked**: the window, the origin, the form, the types and the sizes. The title gets no token, no account ID and no address of
  the API. What it asks for, the app asks the [services](#services-of-a-title) with the person's own sign-in.
- **When something covers the title**, such as a menu, a question or another tab, it gets `pause`, then `resume`.
- **Leaving takes no time.** The page goes at once. Its frame stays out of sight until the title has said `closed` and the last save has an answer, for
  3.5 seconds at most. When a save has failed already, the app asks first.
- **When a tab begins with a title**, from a link on another website, the app puts the title's page into the history before it. Back then leads there.
- **What a title needs** (`requires`) is looked up before the start. If the browser or the player lacks it, the app names it and starts nothing.

### Explore starts the next preview early

While a card is on screen, Explore loads the next one out of sight, where the connection allows it and the browser can move a frame without loading it again.
It asks for the launch with `ahead` and lets the frame in to its address. On a device with at least 8 GB of memory and 8 processor cores, the preview also starts, paused and
silent. This is the one place where two titles can be there at once, against the format's advice in
[SEC-17](https://ayrport.org/rules/#SEC-17). They have different origins, and the second one gets no input. The start counts once the card is on screen, when the app says
`shown`. After ten minutes it is thrown away.

## Services of a title

`POST /api/works/{workId}/services?release={releaseId}` takes the [format's requests](https://ayrport.org/format/) as they are, with the person's
sign-in, and answers with the format's results:

```json
{ "service": "saves.save", "with": { "slot": "main", "data": { "level": 3 }, "revision": 4 } }
```

```json
{ "result": { "slot": "main", "revision": 5, "savedAt": "2026-12-31T12:00:00Z", "savedBy": "1.2.0" } }
```

- `saves.list`, `load`, `save` and `delete`, `settings.load` and `update`, `scores.submit`, `mine` and `top`, `achievements.unlock` and `list`, and `person.get`. For
  [rooms](game-services.md#rooms): `rooms.create`, `join`, `read`, `send`, `leave` and `ticket`.
- Problems have the format's codes: `invalid`, `not-found`, `conflict`, `too-large`, `full`, `busy` and `unavailable`. Without one of them, the app tells the title `failed` if the request
  may have arrived, and `unavailable` if it certainly didn't.
- `release` is the version that asks. Without it, the active one is meant. A maker's own test adds `test=true`, and has scores, achievements and rooms of its own.
- For a visitor the app answers from the browser's storage, by the same rules, and sends nothing.
- Live events of a room go over a WebSocket at `/api/works/{workId}/rooms/{roomId}/socket`. The app opens it with a ticket from `rooms.ticket`, which works once
  and for 30 seconds. The title sees neither.
- `PUT /api/works/{workId}/name` `{ "shown": true }` is the person's answer whether this title may have their handle.
  `DELETE /api/me/names` takes back every yes.

[Saves, scores and other services](game-services.md) is the guide for makers, with the limits.

## The Explore feed

`GET /api/explore?limit=8&cursor=…` returns `{items,nextCursor}` for approved previews
of public titles, where discovery is on. Use the current [feed preferences](playing.md#choose-what-explore-shows).

| Parameter | Values |
|---|---|
| `sort` | `random` (the default), `trending`, `experimental` or `personalized` |
| `includeMature` | `true` for [titles with mature themes](#mature-themes) too |
| `following` | `true` for only the titles of people and Teams that the person follows. Empty for a guest |
| `hide` | Some of `seen` and `won`, with commas: the cards that the person saw, and the challenges that they won. Nothing for a guest |

- Omit the cursor on the first request. Pass the opaque next cursor unchanged until it is null, and keep the other parameters the
  same across pages. Request again without a cursor for a new shuffle.
- What the person sees, wins and likes counts from the next shuffle on, so the order stays while they read it.
- A page may be empty and have a continuation when publishers are offline.
- A malformed cursor, an unknown `sort` or `hide`, or a limit outside 1–20 is a 400.

Every order is a weighted draw: a title with twice the weight comes before another twice as often. Of five cards of a kind, about one
is drawn as in `random`.

| `sort` | The weight |
|---|---|
| `random` | The same for all |
| `trending` | Grows with the square of the title's score: the likes of the last seven days, the signed-in players of the last seven whole days, each counted once, and the guests' plays on those days, up to 50 |
| `experimental` | Up to five times as much for a new title, down to about 2.5 times after 14 days, and less the higher the score |
| `personalized` | Grows with the square of how well the title suits the person, and a little with the score. It suits them when its labels are those of titles they liked, saved, played or won, rare labels counting more, and when they follow its maker. Titles they know already get no advantage. The same as `trending` for a guest and until the titles they know and the makers they follow are three together |

`PUT /api/explore/seen/{cardId}` marks a card as seen by the signed-in person (204; 90 a minute). The ID is its `previewId`, or its
`workId` if that is null. The web app sends it after a second on screen, and only for people who leave out what they've seen.
It is kept for 180 days. `DELETE /api/explore/seen` forgets all of the person's (204).

A card is one [preview](#previews). Ask for a new launch each time it is opened.

`GET /api/explore/daily` returns `{day,challenge}`: the UTC date, and the one challenge that everybody gets on that day, or
null while no title has one. It is the first of that day's own random shuffle, so it only changes during the day when its
title goes offline or a new one comes before it. It never has mature themes.

## Previews

[Previews](gamelets.md) come from `ayr.json` of the active version. They have the title's audience, moderation, download limit, likes and discussion.

| Request | |
|---|---|
| `GET /api/works/{workId}/previews` | The previews of a public title in the order of the file, as cards of Explore |
| `GET /api/works/{workId}/previews/progress` | `{ workId, completedIds, total }`: the challenges that the signed-in person has won |
| `GET /api/workspaces/{workspaceId}/works/{workId}/previews[?release=]` | All of [a version](#the-version-that-an-editor-reads), with `shown`, for Studio |
| `PUT /api/workspaces/{workspaceId}/works/{workId}/previews/{preview}[?release=]` | `{ "shown": false }` turns one off, by its ID and so for every version that has it, also before it is active |
| `POST /api/works/{workId}/launch` | `{ "preview": "five-lights" }` [starts one](#start-a-title), without an account |
| `POST /api/works/{workId}/launches/{launchId}/shown` | 204. A start with `ahead` counts from here on |
| `POST /api/works/{workId}/launches/{launchId}/won` | `{ previewId, completed, firstWin }`. Records the signed-in person's win of a challenge |

`preview` is the ID in the file, and `previewId` the one for "seen" and "won". A card has `mode` (`challenge` or `excerpt`), `title`, `objective`, `seconds`, `continueAt`, and from
the title `language` (of all these texts), `creators`, `content`, `accessibility` and `requires`. A win is what the player's browser says.
