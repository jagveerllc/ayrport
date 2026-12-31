---
title: Multimedia releases
description: "Build, test and package one web release with optional interactive previews."
---

A title has one identity, one workspace and one set of permissions. A version of the title can offer text, sound, video, images and interactive scenes together. The [project and release specifications](../spec/artifacts/README.md) define the files a creator can exchange with Studio.

See [API v1 and the cutover checklist](artifact-api.md) for deployment and client integration.

## Deployment boundary

Use a coordinated upgrade for this cutover. Stop intake and drain outstanding uploads before switching versions. Take a matched backup of the database and the private and release files. Start from an empty content catalog on new installations. There is no automatic deletion or conversion of existing content. Keep financial, customer, moderation and account records under their normal retention policies.

Apply the database migrations before starting the new API. Run the API, background workers, web application and package processor from the same revision. Do not let old workers consume the new queue. A processor which understands only version 2 rejects a version 3 declaration at the existing manifest path. Restore all components together if a rollback is required.

## Access and storage

The existing web delivery path and title key continue to carry ownership, access, billing and reports. Internally, the database and some APIs call these titles games. A release stores a verified declaration in `GameReleases.ArtifactJson`. Only validated releases associated with the matching title are eligible for playback. The editor can inspect multiple versions, while discovery must use the active version only.

An action is the verb shown to a visitor. Categories are search labels. Neither can enable a service, change an entitlement, grant permission to publish, or authorize access to a file. A list of requested capabilities may further restrict the services allowed by the host.

The web configuration exposes `settings.artifactStudioEnabled` when private projects, authoring, web titles, publishing, processing and delivery are all available. This describes instance capabilities. The server checks workspace and title permissions for each operation. Turning off authoring should leave a publisher's ability to submit an externally prepared build intact.

## Uploading a version

Run `python3 -I tools/artifacts/artifact.py pack examples/artifacts/the-last-ferry --out ferry.zip` from the repository root to produce a demonstration release. Run `python3 -I tools/artifacts/artifact.py check ferry.zip` to check a release locally.

Send the ZIP as `application/zip` with the `Ayrport-Release-Schema: 3` header on the existing uploads endpoint. For multipart uploads, send this header on completion. Missing or unsupported schema information can cause rejection at intake or verification.
Check the manifest and the request header before retrying.

Include any SDK scripts you need in the build itself. The processor adds no script to a version 3 package.

A Ready result means the verified files are stored. The publisher must explicitly select the version, then publish the title for the intended audience. Replacing a version never silently changes that audience.

## Editing and recovering a project

A private project contains a recipe, text files and references to binary assets. The default static recipe publishes **every file in the project**. Keep private notes, credentials and material you do not have permission to publish outside it. A missing declaration gets exactly the CLI's minimal version 3 manifest. No other files may be added, omitted or changed between review and storage.

Studio uses the workspace title's `/draft` resource. Save each binary at `/draft/files/{sha256}` first. Include exactly the distinct lowercase SHA-256 values referenced by the project in the draft's `files` array. Files are private to that title. Text and project metadata share a 2 MiB limit. Use at most 1,000 files and 64 MiB per binary. A project may be saved before its entry point works.

To save, supply both the draft GUID and the current `If-Ayrport-Release-Revision` counter. A conflict means another edit or version changed what you reviewed. Read the latest draft before applying your edits. To submit a static version, send the same counter and `If-Ayrport-Draft-Revision` together with `Ayrport-Project-Mode: full` and the version 3 upload header. The server checks the frozen files again when the verified package returns.

A workspace editor can reopen `/releases/{releaseId}/source` for a retained project version. Its files stay pinned even after a later draft drops them. Restoring the project makes a new draft and keeps the published version unchanged. The private source ZIP includes project.json, a README and a source directory. Keep the ZIP unchanged for reimport. To use an external editor, extract the source directory and edit a copy.

## Testing a static draft

Start a test with `POST /api/workspaces/{workspaceId}/games/{gameId}/builds`. Send the current draft revision and the release counter as strings in `revision` and `releaseRevision`. The server grants a 15-minute lease on that draft. A static project needs no build machine. The test borrows the current private files and never creates a release. Each test gets a new origin and a one-use ticket in the URL fragment. Keep that URL private.

The test frame has no player bridge. Scores, purchases, saves and achievements are unavailable. Scripts can load the project's own files. Service workers and nested frames are blocked. Permissions and revisions are checked again on file requests. Use `DELETE` on the build's URL to end a test early. Test origins, like play origins, require wildcard DNS and TLS.

After testing, choose **Save version**. Studio sends the tested archive with `If-Ayrport-Build` and both revisions. The server consumes the redeemed lease and verifies the file inventory against the pinned source. If the test expired or a collaborator changed the draft, review the latest project and run it again. Externally created packages use the regular upload endpoint and do not claim a Studio test.

## Building Web and Godot projects

Use **Examples** to replace a draft with an independent editable copy. Download the existing source first to keep it. The [Godot examples](../examples/godot-starters/README.md) and the [Web example](../examples/web-starters/tidal-light) are part of this repository.

Web and Godot projects have a private source directory and a generated `dist/` tree. Only the contents of `dist/` become public. Each source edit in Studio clears that output. Build again before testing. The same version and review steps apply. With no builder installed, download the source, export with the matching tools and upload the packaged ZIP in Manage.

See [offline recipes](../tools/build/README.md) and [isolation and the private gateway](../deploy/artifact-builds/README.md). Build the `web`, `godot` and `smoke` targets of [artifact-builder.Dockerfile](../docker/artifact-builder.Dockerfile) using a reviewed `TOOLCHAIN` reference with an immutable registry digest. The Godot target expects its data directory under `/opt/ayrport/toolchain`. The smoke target needs a sandbox-capable Chromium. Use the final worker image digests in your deployment. Verify isolation on your worker nodes before enabling the gateway. Never give the web application a container runtime socket.

## Editable examples and media

From **Files & code**, use **Examples**, pick a project and confirm replacement.
Download your current source first if you want to keep an unsaved experiment.
A copy goes into the draft. Future changes to the original never modify that copy.
The examples in `examples/artifacts` use ordinary HTML, CSS, SVG and JavaScript.
They need neither model access nor a build worker.

| Example | First edit |
| --- | --- |
| The Paper Lighthouse | Revise a paragraph in index.html, keep its ID and check the branch choices. Re-record narration for revised text. |
| Tide Lines | Change the words and the line breaks, then test at a narrow width. |
| Coast Gallery | Change the layers of an SVG. Check its alternative text before sharing. |
| Orbit Studio | Change a cue and check motion with reduced motion enabled. |
| Pulse Garden | Edit the score, play an isolated part and compare it with the mix. Keep a recording as a clip and include credits. |

A static project ships **all** files. Keep research material, raw takes and private
layers outside the project. Editing an example does not grant rights to additional
assets. Check permission for recordings, fonts, visuals and voices before publishing.

### A short captioned film

Add a video (prefer WebM), a .vtt file and an optional poster image. Select the
video in Files, choose captions and a poster, then insert into index.html. Browser
controls provide play, pause, mute and seek. Adjust placement in the HTML and use
**Test** to verify playback, including seeking across caption boundaries. Use
`"action":"watch"` and `"categories":["film"]` in ayrport-game.json.
Example cues for a file named captions.vtt follow.

```text
WEBVTT

00:00:00.000 --> 00:00:03.500
A bell rings in the fog.
```

Alternatively, package one locally encoded file from the repository root.

```sh
python3 -I tools/artifacts/artifact.py pack movie.webm --poster still.png --captions captions.vtt --out release.zip
```

A single CLI input video or poster is limited to 32 MiB each, captions to 2 MiB.
Studio limits each uploaded asset to 64 MiB and total source text to 2 MiB, with
separate project, archive and account quotas. A file extension is no guarantee of
decoder support. The smoke test uses FFmpeg to create an original VP8 test pattern,
then checks captions in Chromium at a phone viewport. No hosted transcoder,
long-form streaming, paid audio provider or Csound service is enabled.

### Release integrity

Run `node scripts/starter.mjs` inside spa/ayrport. The build checks each catalog
entry against the committed SHA-256 pins. Studio checks the bytes again before
replacing a draft. For a reviewed update, run the script with `--update`, inspect
the source diff and commit the changed lock with it. When distributing signed
catalogs, sign the exact lock file offline. For example, with an Ed25519 key held
outside the repository, use `openssl pkeyutl -sign -rawin -inkey "$KEY" -in src/app/features/artifact/catalog.lock.ts -out catalog.sig`.
Set AYRPORT_CATALOG_PUBLIC_KEY and AYRPORT_CATALOG_SIGNATURE to the public PEM
and detached signature paths in the verification job. Setting just one fails the
build. Do not mount signing keys in the builder or expose them to the application.

### What the version is

A version says what it is with its `action` and its categories. These are the types that Ayrport has rules for:

| Type | Categories | Actions |
| --- | --- | --- |
| Game | `game` | `play`, `explore` |
| Story | `story`, `book`, `fiction` | `read`, `explore` |
| Poem | `poem`, `poetry` | `read`, `explore` |
| Picture | `graphic`, `gallery`, `image`, `illustration` | `view`, `explore` |
| Music | `music`, `track`, `audio`, `song` | `listen`, `explore` |

Name one type, with any other categories next to it. A version that names two types, none, or a film has no type. That is
fine for a free title, with these differences:

- Only games and stories can have [mature themes](publishing.md#content-label).
- Only for games and stories do [statistics](contracts.md#plays) have the time played and script errors.
- Only a version with a type can [be sold](creator-marketplace.md).

## Explore and the full title

A preview is a separate, runnable website in the release. For example, put a short
intro in `previews/first-steps/index.html` with its own relative assets. Keep the
full page at the root. Declare the handoff in `ayrport-game.json`.

```json
{
  "schemaVersion": 3, "runtime": "web", "entrypoint": "index.html",
  "action": "read", "categories": ["story"],
  "routes": ["sunset"],
  "previews": [{
    "slug": "first-steps", "mode": "continue", "title": "The first steps",
    "durationSeconds": 15, "routeId": "sunset"
  }]
}
```

In Manage, activate the version, then use Previews to select and test a revision
privately. After the title is public, approve the revision for Explore. Repeat for
each new release. A previous approval cannot expose new bytes, even at the same
path. The manifest and separate preview folders are unavailable on full public
launches. The preview host sees only the files in its folder, even for owners.
Use local relative URLs and standard playback controls. Stopping or leaving a
preview destroys its frame, so restarting begins a new session. Do not rely on
localStorage surviving across sessions.

Use `view` for a still, `clip` for an excerpt, `continue` for an approved entry
into the full work, or `challenge` for a playable objective. Only a challenge can
report a win. Continue supplies the approved slot and revision, never a destination
URL. After normal access checks and successful redemption the full artifact may
read its declared section with
`new URLSearchParams(location.hash.slice(1)).get('ayrport_route')`.
Treat that value as a navigation hint, and ignore unknown sections.

The canonical link is `/artifacts/{id}`. The public catalog supports
`GET /api/games?category=illustration`. The response includes the active action and
categories only. A title can be found under several categories and appears once
per result set. Start a new page sequence when changing category or sort.
