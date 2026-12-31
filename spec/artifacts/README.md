# Ayrport artifacts

One work can combine original text, images, audio, video and interactive scenes. The web page controls presentation. Its creator can change any of those elements without selecting a different title type.

## Authoring

A private [project](project.schema.json) has an ordered file list and a versioned build recipe. Each file has UTF-8 text or a reference to a stored blob belonging to this title. Store file hashes in lowercase hexadecimal. Keep paths relative, use forward slashes and reject duplicate paths even when their case differs. No empty segments, dot segments, trailing dots, leading or trailing spaces or file/directory conflicts. The entry can be missing while editing. A static build requires index.html. A Web recipe builds the browser output first. A Godot recipe starts from project.godot and produces a single-threaded Web export.

Only the reviewed release files go to visitors. Never include credentials, a model conversation, a build cache or a private source tree in the release. JavaScript delivered to the browser is visible to the visitor.

## Delivery

A ZIP contains index.html at its root with local dependencies. [Pack a single file or a site](../../tools/artifacts/README.md). The [example](../../examples/artifacts/the-last-ferry) works with no SDK and no manifest. Use the JavaScript SDK only for platform services.

The [release declaration](release.schema.json) is required in every v3 ZIP. Static projects may omit it and receive the CLI’s default declaration. It lives at ayrport-game.json so older processors refuse a version they do not recognize. Never silently strip a declaration to pass preflight. Version 3 requires support from both the processor and verifier. The runtime loads the same index.html for every action. A launch verb and up to twelve category slugs are display hints. A request for a capability grants no permissions. The server applies audience, operator policy, purchase and launch restrictions independently. Persist versioned metadata at activation.

The mixed [fixture](vectors.json) illustrates a cover, a timed clip, a reading handoff and a playable challenge together. Slugs are unique. A continuation targets exactly one declared route. A challenge alone carries an objective. Package each public sample as a directory under previews/<slug>/ with its own index.html and only the files approved for that sample. `shared` names files of the release outside that directory which the sample may load too, each by its exact path. The host serves the directory at the root of the sample's origin and each shared file at its path in the release, and must scope reads to those. index.html, ayrport-game.json and files under previews/ can't be shared, and a directory can't have a file at a shared path. A sample gets no normal player services. A sample and its approval belong to one release. Treat every file under that directory and every shared file as public when approving it: the approval covers the bytes of all of them. Never ship or share full paid content in a preview.

The maximum manifest size is 32 KiB and eight levels of JSON nesting. Reject duplicate object keys and unknown fields before use. The release limits are 256 MiB archived, 512 MiB expanded, 2,000 files and 4,000 entries including directories. A short video must fit the same bounds. Reject unsupported sizes before dispatch. Keep original files when offering compression. Large streamed assets require a separately verified design.

## Verification

Run `python3 spec/artifacts/test_contract.py` with the repository's pinned JSON Schema dependencies from spec/artifacts/requirements.txt. The schemas describe JSON structure. Additional tests cover unique preview names and known routes. The package processor and verifier must additionally verify paths, shared files, sizes, inventory and media access. Keep the test vectors shared between implementations.
