# Multimedia API v1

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
make a version public. Keep leases, signed URLs and raw source out of logs.

A missing title and absent access can both return 404. A 400 indicates an
invalid request. A 409 requires refreshing state and reviewing changes again.
Respect `Retry-After` for a 429. For a lost response, inspect the upload or
release list first. Direct ZIP uploads are not idempotent. Repeat a multipart
completion with the same bytes, version, part IDs and schema. Reuse a connector
creation request ID only for an identical retry.

## Cutover

1. Freeze writes and drain uploads. Preserve a matched database and file backup.
2. In a disposable restore, apply migrations with the matching version of the API.
   Run `psql -X -f tools/artifacts/check-cutover.sql` using the target's connection
   settings. It runs in a read-only transaction and prints counts and fingerprints.
   A nonzero exit blocks the switch. Verify stored bytes separately.
3. This release has no conversion path for earlier content. Provision fresh content
   storage and a fresh Ayrport database when starting over. Keep the previous
   installation offline with its originals. Protect receipts, grants and reports.
   Never point an empty installation at a paid catalog with unresolved grants.
4. Compare the same report after restore, test a buyer and a guest, then switch
   readers and writers together. A rollback restores the matched old installation.
   Do not let an old processor take new work.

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
