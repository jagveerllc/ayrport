# Multimedia releases

A title has one identity, one workspace and one set of permissions. A version of the title can offer text, sound, video, images and interactive scenes together. The [project and release specifications](../spec/artifacts/README.md) define the files a creator can exchange with Studio.

## Deployment boundary

Use a coordinated upgrade for this cutover. Stop intake and drain outstanding uploads before switching versions. Take a matched backup of the database and the private and release files. Start from an empty content catalog on new installations. There is no automatic deletion or conversion of existing content. Keep financial, customer, moderation and account records under their normal retention policies.

Apply the database migrations before starting the new API. Run the API, background workers, web application and package processor from the same revision. Do not let old workers consume the new queue. A processor which understands only version 2 rejects a version 3 declaration at the existing manifest path. Restore all components together if a rollback is required.

## Access and storage

The existing web delivery path and title key continue to carry ownership, access, billing and reports. Internally, the database and some APIs call these titles games. A release stores a verified declaration in `GameReleases.ArtifactJson`. Only validated releases associated with the matching title are eligible for playback. The editor can inspect multiple versions, while discovery must use the active version only.

An action is the verb shown to a visitor. Categories are search labels. Neither can enable a service, change an entitlement, grant permission to publish, or authorize access to a file. A list of requested capabilities may further restrict the services allowed by the host.

The web configuration exposes `settings.artifactStudioEnabled` when private projects, authoring, web titles, publishing, processing and delivery are all available. This describes instance capabilities. The server checks workspace and title permissions for each operation. Turning off authoring should leave a publisher's ability to submit an externally prepared build intact.

## Uploading a version

Run `python3 -I tools/artifacts/artifact.py pack examples/artifacts/the-last-ferry --out ferry.zip` from the repository root to produce a demonstration release. Run `python3 -I tools/artifacts/artifact.py check ferry.zip` to check a release locally.

Send the ZIP as `application/zip` with the `Ayrport-Release-Schema: 3` header on the existing uploads endpoint. For multipart uploads, send this header on completion. An absent or mismatched schema for a version 3 release fails processing with `package-invalid-manifest`. Unknown header values fail before storage. Include any SDK scripts you need in the build itself. The processor adds no script to a version 3 package.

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
