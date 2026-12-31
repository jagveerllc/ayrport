---
title: Multimedia API v1
description: "Discover the project and package contract, send private source and verify a release."
---

Start with `GET /api/artifacts/v1`. A compatible server returns `version: 1`,
`releaseSchema: 3`, `projectFormat: "artifact-v1"` and relative URL templates
in `operations`. Check `studio` before editing a project and `managedBuilds`
before compiling. These flags describe the installation. Every operation still
checks the caller, workspace, title and relevant limits. The server keeps the
existing `games` URL segment and the original title ID as its storage key.

## Building a version

Resolve the templates with a workspace ID and a title UUID. Use an ordinary
authenticated browser session for Studio operations. The [connector](agents.md)
has a separate authorization flow for agents. A previous write grant cannot read
private projects. Uploading a standalone ZIP needs no access to private source.

| Operation | Request | Result |
| --- | --- | --- |
| Read draft | GET `draft` | Current draft and `X-Ayrport-Release-Revision`, or 204 with the same header for an empty project |
| Save draft | PUT `draft` | Send the previous draft revision and the exact release counter in `If-Ayrport-Release-Revision`. A changed base requires a new read |
| Compile | POST `compile` | Submit the draft and release revisions. Managed recipes need an enabled gateway |
| Test | POST `test` | Send `revision` and a decimal string `releaseRevision`. Open the resulting single-use link only in the editor |
| Cancel | DELETE `test/{id}` | Stops access to that test |
| Submit ZIP | POST `upload` | Send `application/zip` and `Ayrport-Release-Schema: 3`. Poll the returned upload ID until Ready or Failed |
| Complete parts | POST `complete` | Use the same schema header and the ordered part IDs, SHA-256 and version of the upload |
| Review | GET `review` | Compare the release ID, profile, version and previews with the intended build |
| Export | GET `source` | Retrieve the project snapshot when the author supplied one and the session has permission |
| Activate | PUT `activate` | Requires a separate decision. Supply `releaseId` and the current state token for API keys. The listing still has its own audience and publication rules |

For a version built from Studio, submit `If-Ayrport-Build` with the ID of the
current test, `If-Ayrport-Draft-Revision` and `If-Ayrport-Release-Revision`.
The server checks the exact bytes, including linked files. Test runs never
make a version public. The private frame blocks all Web Workers, so provide a
main-thread path. Studio must load the entry document with a successful GET and
the creator must check playback before saving. A ticket or HEAD request alone
cannot establish delivery. For `test-expired`, rerun Test before saving. For
`draft-conflict`, compare the shared source and release counter first.
Keep leases, signed URLs and raw source out of logs.

A missing title and absent access can both return 404. A 400 indicates an
invalid request. Resolve a 409 according to its problem code before retrying.
Respect `Retry-After` for a 429. For a lost response, inspect the upload or
release list first. Direct ZIP uploads are not idempotent. Repeat a multipart
completion with the same bytes, version, part IDs and schema. Reuse a connector
creation request ID only for an identical retry.

## Cutover

Titles from before schema 3 can't be converted, and the app doesn't open them: while the database has one that isn't
deleted, the new version doesn't start. Start over with an empty catalog.

1. Stop the API and the workers. Preserve a matched backup of the database and the files.
2. Rehearse the next steps on a disposable restore first.
3. [Empty the catalog](#start-with-an-empty-catalog), or provision a fresh database and fresh storage.
4. Apply the migrations with the matching version of the API. Run
   `psql -X -f tools/artifacts/check-cutover.sql` with the target's connection settings. It runs in a
   read-only transaction and prints counts and fingerprints. A nonzero exit blocks the switch.
5. Start readers and writers together, and test a buyer and a guest. A rollback restores the matched old
   installation. Do not let an old processor take new work.

### Start with an empty catalog

This script works before and after the new version's migrations. Run it as the role that owns the tables, while the
API and the workers are stopped:

```bash
psql -X -v confirm=empty -f tools/artifacts/clear-catalog.sql
```

In one transaction it removes every title with its releases, uploads, pictures, recordings, drafts and projects, and what
people left on titles: saves, scores, achievements, settings of a game, plays, likes, comments, bookmarks, collections and
jams. API keys, names beside scores, profiles and who follows them, addresses, notification settings, records of deleted
accounts, used allowances and spending stay. It prints the number of rows of every table before and after.

It stops when a title is or was for sale in Studio. Accounts knows who bought what: end the listings and settle the purchases
there, then add `-v sales=settled`. Titles that you [sell yourself](workspaces.md#paid-titles) are in `Commerce:Resources`,
which the script can't see. Settle those too, and take them out of the settings.

Then empty the storage. Ayrport won't: it only deletes the files of releases that are in its database.

| Storage | Delete | Keep |
|---|---|---|
| Upload bucket | everything: `uploads/`, `upload-parts/`, `media/`, `audio/` | |
| Release bucket | `releases/`, `encoded/`, `media/`, `audio/`, `drafts/` | `shared/`, the [shared libraries](configuration.md#shared-libraries) |
| `Storage:Root` | `uploads`, `upload-parts`, `staging`, `releases`, `encoded`, `media-sources`, `media-staging`, `media`, `audio`, `drafts` | `shared` |

### Verify stored bytes

On an offline local restore, run this from the checkout using the source database
of the snapshot. For object storage, first restore the same keys to a separate
local directory. Keep the inventory private. Supply an empty inventory only on
a new installation, with `--allow-empty`.

```bash
set -o pipefail
psql -X -q -v ON_ERROR_STOP=1 -f tools/artifacts/release-files.sql |
  python3 -I tools/artifacts/verify-storage.py /path/to/storage
```

The command checks the length and SHA-256 of each validated release file,
including free previews. The check does not prove that an unused object has
been erased or that a private draft asset, user entitlement or external payment
has been restored. Verify those separately before reopening the installation.

## Private Studio assistance

Private source and public release tools have separate permissions. In the signed-in editor,
`GET /api/workspaces/{workspaceId}/games/{gameId}/draft/assistant` returns `enabled`.
When enabled the response includes the operator's disclosure, provider and model, maximum
operator cost in USD millionths, number of files, total character limit and a notice hash.
Changing provider, endpoint, price, model or disclosure invalidates prior notices. API keys
and delegated MCP clients cannot spend the installation's budget through this endpoint.

The editor posts a separate, deliberate request to that same URL after showing the selected text.

```json
{
  "requestId": "72cff336-4079-4712-831d-aacfcb98bd0c",
  "revision": "54115381-4077-4c57-aba7-f328d9e11c69",
  "releaseRevision": "1",
  "notice": "<current hash>",
  "brief": "Describe the sunrise in the opening line.",
  "files": [{ "path": "index.html", "start": 40, "end": 61 }]
}
```

The service takes the text from that exact saved draft. Start is inclusive and end exclusive,
in UTF-16 units against the original line endings. Omit both offsets for a whole file.
The limit is four unique selections and 16,000 characters in total, with a separate byte budget.
Generated outputs and plugin instructions are excluded. This version takes text only.
Review any material before sending it. Pattern checks cannot catch every credential.

The response contains the original three identifiers, a summary and replacement text per selected
path. The broker cannot publish, edit the shared project or run commands. Reviewing a proposal
is local. Apply refreshes the terms and uses the ordinary draft revision check. Undo saves another
revision. Discard or stop leaves the saved source unchanged. If a request may have reached the
provider, the operator allowance remains reserved even when the editor disconnects.

### Optional media

`GET /api/workspaces/{workspaceId}/games/{gameId}/media-jobs` lists the operator's individual
image, instrumental audio and synthetic voice offers. The creator approves rights and the
specific offer for each job. Voice uses an approved voice and language and an exact non-empty
line from a saved Markdown or text file. Editing that line invalidates the job. A candidate needs
a matching safe, licensed receipt and verification before it can be accepted. Insert adds an
asset to the current draft. Publication always requires a separate decision.

See [the broker](../tools/agent/README.md) for private deployment requirements and
[charge reconciliation](media-reconciliation.md) for unresolved receipts.
