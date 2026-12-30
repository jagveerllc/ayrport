---
title: Assistants and API keys
description: "Make and publish games, stories, poems, graphics and music from ChatGPT, Claude, Gemini, Codex or Claude Code, or from a script with a key."
---

An assistant that you connect can save what you make together in one of your workspaces, and publish it when you ask. A script uses
an [API key](#api-keys).

## Connect an assistant

Open **Settings**, then **Connect an assistant** (`/connect`), choose your client and follow the steps. You sign in to Accounts and
choose **one** workspace and [what the assistant may do there](#tool-permissions). [Set up your assistant](connect.md) has the steps
for each client, how to end a connection, and what to do when one doesn't work.

Never paste access tokens or credentials into prompts or game files.

## From a chat to Ayrport

An assistant can save whatever you make together: a game, a story, a poem, graphics or a track. You need an editor role in a
workspace that may publish, and the assistant needs permission to write. Publishing is a permission of its own, which you can
leave out until you want it.

1. Make something, then ask for it. “Save this poem on Ayrport.” “Make a small game where I steer a boat through gates with a
   finger or the arrow keys, and save it on Ayrport.”
2. The assistant saves a private draft and answers with a preview. When a [file is missing](#files-from-a-chat), it gives you a
   link or a box for it.
3. Look at the preview. Try a game's controls and layout on the devices it is for. Previews open in Ayrport. No game runs in the
   chat.
4. Choose who can open it and ask for that: “Publish it for my team”, or “Publish it for everyone”.
5. To change it later, ask for a new version. A published title stays as it is until you ask to publish the new version, and
   you can put an earlier one back.

| Kind | What the assistant sends | Files |
|---|---|---|
| Game | Up to 96 HTML, CSS, JS, MJS, JSON, SVG and TXT files, 1 MiB together, with `index.html` at the root | A game with pictures, sound or WebAssembly goes into a ZIP |
| Story | Scenes with a title, text, an optional SVG drawing and choices. Ayrport makes the reader around them | A story that was built another way goes into a ZIP |
| Poem | The text, up to 64 KiB, with its lines and spaces as they are | None |
| Graphics | One to eight pictures with descriptions, drawn as [SVG](media.md#svg-graphics) | PNG, JPEG or WebP up to 16 MiB each |
| Track | The lyrics, and where the sample starts | An MP3 or WAV up to 96 MB, and a cover |

A game can keep progress and scores with the [game SDK](engines.md#game-services). The assistant loads `ayrport.v2.js` in `index.html` and
doesn't need the file: Ayrport adds it. An assistant that doesn't know the SDK can read the [reference](game-services.md).

Your instance may have only some of these kinds, and some need more than a workspace: graphics, tracks and builds need storage and a
processor ([features](configuration.md#what-people-can-do-here)).

Changing a field of a published title shows at once. A title that a [moderator hides](workspaces.md#moderation) is offline
and can't change until they show it again. Use Studio to invite people, to delete a title, a version or a scoreboard, and to choose
a story's [excerpts](publishing.md#publish-the-story-and-its-excerpts).

### The page of a game or story

- **Pictures.** “Add these pictures to my game: the first as the cover, the others as screenshots.” A page has a logo and up to
  eight pictures, and the first of them is the cover. The assistant can draw them as SVG, or take PNG, JPEG and WebP
  [files](#files-from-a-chat). It can also describe them again, change their order and remove some.
- **Scores.** “Add a scoreboard for the best time, and an achievement for the first win.” The game's code names both, so the assistant
  sets them up while it writes the game.
- **Everything else on the page**: the title, description, labels, controls, credits, links, color, and what readers should know
  about a story.

The pictures, scores and texts belong to the title and not to a version. On a published title a change is visible at once, a new
picture as soon as Ayrport has checked it.

### Change what you made before

“Make the boat in my game faster.” The assistant reads the version that is there and saves the next one: the text of a poem, the
lyrics of a track, the scenes of a story, or a game's files. It reads text files of up to 4 MiB, 100,000 characters at a time.
Pictures, sound and WebAssembly it can only list, so a game that has them needs a new ZIP. A long story, one that another tool
made, or one with narration is read as files too. Pictures and recordings that stay don't have to be sent again.

### Files from a chat

A chatbot can write text and drawings into a request, but not every one can hand over a picture, a recording or a build.

- **ChatGPT** passes files of the chat along. Ayrport fetches those of up to 32 MiB, from
  [the hosts it knows](configuration.md#what-people-can-do-here) only.
- **In any other client**, or when a file doesn't come through, the assistant gives you a link. The page behind it says which files are
  missing. Drop them there. Clients that show widgets have the same box in the chat.
- **An assistant with a shell**, such as Claude Code or Codex, sends the files itself with the command that comes with the link.

A link works for an hour and without signing in. Whoever has it can add the missing files to that one draft, or the missing pictures to
the page of that one title, and nothing else: it can't publish, replace a file or read the workspace. When the files are there, Ayrport
checks them and makes the version, or puts the pictures on the page, by itself. Ask the assistant for a new link when one has ended.

## Tool permissions

| Permission | Tools | Access |
|---|---|---|
| `ayrport.read` | `ayrport_context`, `ayrport_catalog`, `ayrport_play` | Connected workspace, public games, controls and play links |
| `ayrport.read` for workspace editors | `ayrport_titles`, `ayrport_title`, `ayrport_stats`, `ayrport_upload_status` | Studio listings with their price and how their sale stands, private previews, versions, workspace limits and aggregate activity |
| `ayrport.write` | `ayrport_save_game`, `ayrport_save_story`, `ayrport_save_poem`, `ayrport_save_graphic`, `ayrport_save_track`, `ayrport_save_artwork`, `ayrport_edit_artwork`, `ayrport_edit_scoring`, `ayrport_edit_title`, `ayrport_edit_release`, `ayrport_read_version` | New titles and versions as private drafts, what the workspace's own versions contain, the page's texts and pictures, scoreboards and achievements, version numbers and notes |
| `ayrport.publish` | `ayrport_publish`, `ayrport_unpublish` | Publish for an audience, change who can open a published title, publish another version, take a title offline |

An owner's assistant can set the **price** of a draft that was never public, with `ayrport_edit_title`. It can't make a paid title free, change the
price once the title was public, or put a title on sale: Studio shows the price, and its owner publishes it there.

Every connection requires read access. Writing or publishing requires current editor access and a
workspace with publishing rights. Editing a live listing, or the number and notes of the live version, requires
**both** permissions. Workspace limits and moderators' decisions apply. Player records, saves,
moderation, keys and administrative actions are outside the connector. What an assistant reads, the files of your
drafts included, goes to its provider.

A save tool without `titleId` makes a new title, and with it adds a version to that title. On a private draft the new version is the
active one at once. On a published title people keep seeing the published version until `ayrport_publish` puts the new one in place. A poem,
graphics or a track that is published takes a new version only from a connection that may also publish.

## Desktop builds

[Connect](connect.md#add-the-connection) Codex or Claude Code on the computer that has the build. For a built folder or ZIP, download
`ayrport-desktop-upload.py` from the same Ayrport site. Use Python 3.10 or later and replace the origin,
title ID and `dist` path below. The assistant tells you the ID when it saves the game. The offline check verifies ZIP structure and
the optional `ayrport-game.json` manifest. Final validation runs on the server. Include only game files: the helper
refuses hidden files, source maps and files that look like credentials unless you name them with `--allow PATH`.

```sh
python3 -I ayrport-desktop-upload.py --check dist
python3 -I ayrport-desktop-upload.py --url https://app.example.org --game TITLE_ID dist --version 1.0
```

The uploader asks for its own one-time browser authorization at the issuer the app names
(`--issuer` refuses any other). Choose the workspace that owns the
game. It requests read and write access, uploads the package and checks validation. It doesn't request
publishing access. Use Studio or a connection with publishing permission for that step. For unattended
CI, use the [pipeline uploader](publishing.md#upload-from-a-build-pipeline) with an API key.

## API keys

Use a key for a script, or for a client that takes one instead of signing you in.

1. Open **Settings** in the account menu, then **API keys** (`/settings/api-keys`).
   Check the workspace name, then choose **New API key**.
2. Name the client and choose [permissions](#tool-permissions). Read is included. Add Write to save drafts and
   upload builds, and Publish to publish a title or another version of it. Keys expire after 90 days by default.
3. Copy the secret once into your client's secret store. Configure Streamable HTTP at your app's
   `/mcp` URL with the key as a bearer token. For a script, use the HTTP example on the page.
   See the [supported API routes](contracts.md#api-keys).
4. Revoke a key on the same page to stop access. To rotate, make a replacement, switch clients and
   revoke the old key. Keep keys out of prompts, URLs and game packages. Owners and Admins see everyone's keys of
   their workspace and can revoke them.

### Set up a game from a script

Use a personal API key on the [HTTP API](contracts.md#api-keys) for
[logos and gallery images](media.md#seeding-media-for-existing-games), [scoreboards](contracts.md#scoreboards)
and [achievements](contracts.md#achievements). An assistant has [tools](#the-page-of-a-game-or-story) for them.
Read lets an editor inspect the current settings. Add Write for a draft and both Write and Publish
for a published game. A live game's changes apply to its current release too.

For a new draft, set `AYRPORT_API_KEY` through your secret store and `GAME_ID` to the ID from
Studio. Replace the example origin and use your game's board and achievement IDs.
The example uses curl and jq. Run the achievement update only after reviewing the list,
because it replaces **all** achievement definitions.

```sh
API=https://ayrport.example.org
ayrport_request() {
  printf 'Authorization: Bearer %s\n' "$AYRPORT_API_KEY" | curl -fsS -H @- "$@"
}
WORKSPACE_ID=$(ayrport_request "$API/api/api-keys/current" | jq -er '.workspaceId | @uri')
GAME="$API/api/workspaces/${WORKSPACE_ID:?}/games/${GAME_ID:?}"
ayrport_request "$GAME/boards"
ayrport_request "$GAME/achievements"

ayrport_request -X PUT -H 'Content-Type: application/json' \
  -d '{"title":"Best time","order":"ascending","format":"time","decimals":0}' "$GAME/boards/best_time"
ayrport_request -X PUT -H 'Content-Type: application/json' \
  -d '{"achievements":[{"id":"first_win","name":"First win","hidden":false}]}' "$GAME/achievements"
```

## Server contract

- Accounts grants connections. [`Features:connectors`](shared-settings.md#features) turns them off, and
  `Features:mcp` the whole endpoint. The resource is `App:PublicUrl` followed by `/mcp`. A request with no credentials receives a bearer challenge with
  `resource_metadata`. Both `/.well-known/oauth-protected-resource` and
  `/.well-known/oauth-protected-resource/mcp` describe this resource.
- The stateless Streamable HTTP server accepts API keys or a distinct OAuth bearer for `/mcp`
  and the two ZIP endpoints. Every OAuth request introspects the grant with Accounts,
  verifies the resource and expiry, checks the
  selected workspace and filters tool discovery and invocation. Separately, Studio checks the person's
  current membership and entitlements. A browser session or a connection to another
  product cannot substitute for this grant.
- `POST /mcp/games/{gameId}/uploads?version=...` takes a raw `application/zip` body and returns HTTP 202
  with the upload record. `GET /mcp/games/{gameId}/uploads/{uploadId}` returns its status. Both use the
  grant's workspace. The usual ZIP checks, workspace limits, isolation and retention apply. Text files and scenes are packaged
  into ZIPs before the same checks. All ways to upload share five attempts per minute per subject.
- `ayrport_save_story`, `_save_graphic`, `_save_track`, `_save_game` and `_save_artwork` list their file fields in `openai/fileParams`. A file is
  `{download_url, file_id, mime_type, file_name}`, and only `https` addresses of `Assistants:FileHosts` are fetched, redirects included.
- A version with missing files answers `status: "Waiting"`, `missingFiles` and `upload`: the page for the person, and the address, key
  and command for a client that has the files. The [upload link](contracts.md#upload-links) is that key.
- Changes to a listing, release or publication take the current `stateToken` from `ayrport_title`. Read it again after a conflict.
  A grant never replaces the account's workspace list.
