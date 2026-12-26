# Ayrport game SDK

- The [**Stories reader and creator tools**](stories/README.md) include six illustrated templates,
  local preview, narration, branching choices and an excerpt simulator.
- **JavaScript**: [`javascript/ayrport.v2.js`](javascript/ayrport.v2.js) is Ayrport game services v2, a
  browser API for cloud saves, preferences, scores, leaderboards, achievements, rooms, live events, the
  loading and ready signals of Ayrport's player, and `Ayrport.storage`, which keeps a game's `localStorage` in a
  cloud save. [game-services.md](../docs/game-services.md) is its contract and limits;
  [`ayrport.v2.d.ts`](javascript/ayrport.v2.d.ts) has its TypeScript types. The
  [engine-neutral demo](../examples/web-game/README.md) uses it.
- **Godot**: the [`addons/ayrport`](godot/README.md) add-on calls the same SDK from GDScript (the `Ayrport`
  autoload) and packages Web exports for Ayrport. The [cloud save demo](../examples/cloud-save-demo/README.md)
  uses it.
- **Uploading from your computer**: `ayrport-desktop-upload.py` (served at `/ayrport-desktop-upload.py`)
  [uploads a local build](#uploading-a-local-build) with a one-time browser sign-in.
- **Publishing from CI**: [`upload/ayrport-upload.mjs`](upload/ayrport-upload.mjs) uploads a package with a
  personal API key and can activate the release ([below](#publishing-from-a-build-pipeline)).

Plain HTML and JavaScript games need no SDK just to be played: the SDK is for the services.

Creators download all of this from Creator studio. `python3 sdk/downloads.py` builds those files into
`spa/ayrport/public/sdk`: run it after a change here or in the sample game.

Everything in this folder and in [`examples`](../examples) is under the [Apache License 2.0](LICENSE), unlike the
rest of Ayrport: include it in your game whatever the game's own license, and keep the license notices in the files.

## Include gamelets in a release

The optional `gamelets` array in `ayrport-game.json` declares up to 20 challenges in
the same `index.html`. Give each one a stable `slug`, `title`, `objective` and
`durationSeconds` from 5 to 120. You can include an `achievementId` defined by the game.
The [Godot exporter](godot/README.md#declare-optional-gamelets) can write these declarations.
Run the desktop helper's `--check` before uploading the package.

In an embedded gamelet launch, `Ayrport.game.gamelet` contains the slug and the
regular save, score and room services are unavailable. It is `null` during full play.
Use the separate `ayrport.gamelet.v1` lifecycle and verify the sender, origin and nonce.
The [web example](../examples/web-game/README.md#try-the-same-game-in-explore)
shows the message checks, pause handling and outcome in a playable timed round.
For a challenge won in your ordinary game menu, report the
[`gameletWon` lifecycle signal](../docs/contracts.md#winning-a-gamelet-from-the-full-game)
to share progress with Explore. See [Gamelets](../docs/gamelets.md) for field limits and publishing.

## Uploading a local build

Ask your connected assistant to create a private game or open one in Creator studio. Copy the
game ID from the assistant or the last part of the studio address. To upload the game from a
computer where you can open a browser, download `ayrport-desktop-upload.py` from your Ayrport app’s
`/connect` page or use the [same file in this repository](../spa/ayrport/public/ayrport-desktop-upload.py).
Save it outside the game folder. It needs Python 3.10 or later and no packages.

Export the **playable web build** into its own directory, such as `dist`. Review its contents.
Everything in the export should be safe to share with players. The helper checks paths,
links, common secret filenames and [package limits](../docs/contracts.md#upload-failure-reasons).
It cannot detect secrets embedded in code. You can also use a ZIP in place of `dist`.

Run these commands on the machine with the files. The first checks the export offline.
Use your Ayrport app's address and replace `GAME_ID` with your game ID. You can omit `--version`.

```sh
python3 -I ayrport-desktop-upload.py --check dist
python3 -I ayrport-desktop-upload.py --url https://ayrport.example.org --game GAME_ID --version 1.0 dist
```

The helper signs in at the
authorization server the app names; add `--issuer <HTTPS origin>` to refuse any other. It refuses hidden files
and files that look like credentials or development leftovers. If players need one of them, name it with
`--allow PATH` (its path inside the export).

In the browser, check the sign-in address, select the workspace that owns the game and
allow the desktop client to read and upload builds. The helper requests `ayrport.read` and
`ayrport.write` using PKCE. It keeps the grant in memory and requests revocation when it
finishes. Never paste a token or sign-in callback into chat. If you interrupt the upload,
check Creator studio before trying again and remove any remaining grant where you signed in.

The helper waits for validation and prints one JSON line with `gameId`, `uploadId`,
`releaseId` and a `Ready` status. An unpublished game can automatically switch to this
build. A published game keeps its active release. Ask your connected assistant to preview
the new release, then publish or activate it when you are ready. Publishing and activation
need a separate permission.

## Publishing from a build pipeline

`upload/ayrport-upload.mjs` uploads a game's package from CI with a
[personal API key](../docs/agents.md#api-keys), waits until Ayrport has checked it, gives the
release its version label and notes, and can make it the one players get. It needs Node 20 or later
and nothing else.

1. On your **API keys** page in Ayrport, make a key with Read and Write for the workspace that owns the game. Add
   Publish if the pipeline should use `--activate`. Store the key as the secret `AYRPORT_API_KEY` in the pipeline.
2. Take the game's ID from the last part of its studio address (`/w/<workspace>/games/<game ID>`).
3. From the Ayrport repository root, run the script after the build. Adjust the ZIP and notes paths for your project.

```sh
node sdk/upload/ayrport-upload.mjs \
  --url https://ayrport.example.org --game "$AYRPORT_GAME" \
  --version "1.4.0" --notes-file release-notes.md --activate dist/game.zip
```

`--version` is the release's label in the studio and on the game page: one line of
at most 40 characters, such as a tag or a build number. `--notes-file` names a UTF-8 text file
with what changed, at most 2,000 characters of plain text (line breaks are kept, nothing is rendered
as Markdown or HTML); the script checks it before uploading anything, so a refused file costs no
upload. Both are optional, and the studio can set or change them later
([Release versions and notes](../docs/workspaces.md#release-versions-and-notes)).

The key is read only from `AYRPORT_API_KEY`, never from an argument. `--url` and
`--game` can be `AYRPORT_URL` and `AYRPORT_GAME` instead. The address must
use HTTPS (plain HTTP only for local development hosts such as `*.localhost`), and the script never
follows a redirect with the key. Progress goes to stderr. On success, stdout has one JSON line with
`uploadId`, `releaseId` and `activated`. The last field records whether the script received confirmation
for an explicit `--activate` request. A value of `false` can still mean the release is active.

Even without `--activate`, Ayrport automatically selects **every** validated release of an unpublished
game if no moderator hides it and the uploader still has publishing rights. This replaces the previous
active build and keeps the game unpublished. Check the active release in the studio. A published game
keeps its existing release until you explicitly switch it.

The script exits with 0 for success, 2 for usage errors and 1 for a refusal, processing failure or timeout
(`--timeout` defaults to 600 seconds). A refused package names its [failure reason](../docs/contracts.md#upload-failure-reasons).
Use `--activate` only when you are ready to switch a live game to the new build. The command
does not publish an offline game. To preview an update first, leave off `--activate`, test the build
in Creator studio and select **Activate selected release** when ready.

The key acts as the person who made it, in one workspace and with the permissions they chose. It stops working when
they leave the workspace, when it expires or when they revoke it.

## What the SDK and the page say to each other

You need this only to write a client of your own, for example in another language. The page that shows the game puts two
values in the frame's fragment, `ayrport_origin` (its exact origin) and `ayrport_nonce` (made for this launch). The
start page of a release keeps them in session storage as `ayrport.bridge.v1.origin` and `ayrport.bridge.v1.nonce`
before it opens `index.html`.

A game sends `{protocol: "ayrport.bridge", version: 2, type: "request", id, method, payload, nonce}` to that origin. The
answer has the same `protocol`, `version`, `nonce` and `id`, with `{ok: true, result}` or
`{ok: false, error: {code, message}}`. A message with `type: "invalidate"` ends the session: every call that still waits
has failed. [`ayrport.v2.js`](javascript/ayrport.v2.js) gives up on a call after 15 seconds and checks the origin, the
source and the nonce of every answer.

None of that makes a game trustworthy. The page checks the exact origin, the frame, the nonce, the method and the payload
of each request, and the server checks access and the save's revision. The page makes every call to the API itself: a
game never gets a token, a person's ID or another game's data.
