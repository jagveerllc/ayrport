# Uploading to Ayrport

What a title calls for saves, scores, achievements and rooms is the SDK of the Ayrport format. It isn't part of this repository:
[game services](../docs/game-services.md) says how to use it, and [NOTICE](../NOTICE) names the format's repository, which also has the Godot add-on and the
command that makes `.ayr` files. This folder has two scripts that send such files to an Ayrport:

- **From your computer**: `ayrport-desktop-upload.py` (served at `/ayrport-desktop-upload.py`)
  [uploads a local build](#uploading-a-local-build) with a one-time browser sign-in.
- **From CI**: [`upload/ayrport-upload.mjs`](upload/ayrport-upload.mjs) uploads a file with a
  personal API key and can make it the live version ([below](#publishing-from-a-build-pipeline)).

Creators download both from Creator studio. `npm run downloads` in `spa/ayrport` copies the second one to
`spa/ayrport/public/sdk`: run it after a change here.

Everything in this folder and in [`examples`](../examples) is under the [Apache License 2.0](LICENSE), unlike the
rest of Ayrport.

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
and files whose names look like credentials or development leftovers, as Ayrport does. Rename one that players need.

In the browser, check the sign-in address, select the workspace that owns the game and
allow the desktop client to read and upload builds. The helper requests `ayrport.read` and
`ayrport.write` using PKCE. It keeps the grant in memory and requests revocation when it
finishes. Never paste a token or sign-in callback into chat. If you interrupt the upload,
check Creator studio before trying again and remove any remaining grant where you signed in.

The helper waits for validation and prints one JSON line with `workId`, `uploadId`,
`releaseId` and a `Ready` status. The build isn't active yet, also when it is the title's first. Ask your connected
assistant to preview the new release, then activate and publish it when you are ready. Publishing and activation
need a separate permission.

## Publishing from a build pipeline

`upload/ayrport-upload.mjs` uploads a game's package from CI with a
[personal API key](../docs/agents.md#api-keys), waits until Ayrport has checked it, gives the
release its version label and notes, and can make it the one players get. It needs Node 20 or later
and nothing else.

1. On your **API keys** page in Ayrport, make a key with Read and Write for the workspace that owns the game. Add
   Publish if the pipeline should use `--activate`. Store the key as the secret `AYRPORT_API_KEY` in the pipeline.
2. Take the game's ID from the last part of its studio address (`/w/<workspace>/works/<game ID>`).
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
for an explicit `--activate` request. Without this flag the upload creates an inactive version, also for a new title.
It leaves the previously active version and the audience unchanged.

The script exits with 0 for success, 2 for usage errors and 1 for a refusal, processing failure or timeout
(`--timeout` defaults to 600 seconds). A refused package names its [failure reason](../docs/contracts.md#upload-failure-reasons).
Use `--activate` only when you are ready to switch a live game to the new build. The command
does not publish an offline game. To preview an update first, leave off `--activate`, test the build
in Creator studio and select **Activate selected release** when ready.

The key acts as the person who made it, in one workspace and with the permissions they chose. It stops working when
they leave the workspace, when it expires or when they revoke it.
