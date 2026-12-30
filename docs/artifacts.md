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
