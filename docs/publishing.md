---
title: Publish your first game or story
description: "Create a game or story, upload a web build, preview it, choose an audience and publish updates and samples."
---

For illustrated and interactive work, go to [Publish a story](#publish-a-story). When an upload is refused, find its
message under [If the upload fails](#if-the-upload-fails).

This guide takes a browser game from a folder of built files to a published game in Ayrport's **Creator studio**.
It works the same for plain HTML and JavaScript, Godot and any engine that exports to the web. To try it without a game
of your own, use the sample game at the [end of this page](#try-it-with-the-sample-game).

- [Before you start](#before-you-start)
- [Publish a story](#publish-a-story)
- [1. Create the game](#1-create-the-game)
- [2. Package your build](#2-package-your-build)
- [3. Upload it](#3-upload-it)
- [4. Try the private preview](#4-try-the-private-preview)
- [5. Describe the game](#5-describe-the-game)
- [6. Set the price and who can open it](#6-set-the-price-and-who-can-open-it)
- [7. Publish](#7-publish)
- [Ship an update](#ship-an-update)
- [Publish gamelets](#publish-gamelets)
- [Delete a game](#delete-a-game)
- [If the upload fails](#if-the-upload-fails)
- [Try it with the sample game](#try-it-with-the-sample-game)

## Before you start

You need a workspace that can publish: your Personal workspace, or a Team where you are an Owner, Admin or Member. The
studio tells you when a workspace can't publish yet; its publishing right comes from its plan
([workspaces](workspaces.md#publishing-rights)).

Your game must run as static files in a browser: a built web export, not a source project, a development server or a
native executable.

If you use an assistant such as ChatGPT, Claude or Gemini, it can also
[make the game or story and save it](agents.md#from-a-chat-to-ayrport) as a private draft.

## Publish a story

You need a workspace that can publish, and an Ayrport whose operator turned on story uploads. Games and stories share the same
quota.

### Describe the story

1. In **Creator studio**, choose **Story** under **Create**. If that option is missing, the workspace can't publish or story
   uploads are off. The kind can't change later.
2. Give it a title and create the private draft. Its byline is your workspace's name until you change it.
3. Under **Details**, write the description, and check the byline, the language and how many minutes it takes. Add credits, and
   the accessibility features you tested. The story's page then has its [labels](labels.md) and its [content label](#content-label).

### Write it

Select **Open the story editor** on the draft's page. Start with an empty scene or one of the examples. A scene
has text, a picture, a sound and what comes next: another scene, a choice of two to eight, or the end. The editor lists what is
still missing. **Save version** keeps the story in your workspace, after the same checks as an uploaded ZIP.

While you write, the draft is saved in the workspace by itself. You can go on with it on another computer, and so can the other editors
of your team, one at a time: when two people change it at once, the editor asks which draft to keep. Without a draft it opens the
newest version, also one that the Story tools made. Pictures can be PNG, JPEG, WebP or SVG, and sounds MP3. Photos are drawn again at
up to 2,400 pixels, which also removes where they were taken.

**To work with files instead,** download the **Story tools** from Creator studio, unzip them into an empty folder and follow
their `README.txt`. You need Python 3.10 or later. In that folder, start from a template, then edit
`my-story/story.json` and replace the illustrations. The [tools' guide](../sdk/stories/README.md) has every option.

```sh
python3 sdk/stories/story.py init my-story --format illustrated-story
python3 sdk/stories/story.py check my-story
python3 sdk/stories/story.py preview my-story
python3 sdk/stories/story.py pack my-story --out story-build.zip
```

Preview trusted projects only. Stop the local preview with Ctrl+C before packing.

**With a reader of your own** in HTML, JavaScript or SVG, package your self-contained `index.html` and assets. To offer excerpts,
declare the routes, advisories and samples in a [v2 story manifest](contracts.md#story-packages) and implement the excerpt
bridge.

### Upload and inspect

1. Open **Versions**. What you saved in the story editor is already there. Choose a ZIP you built yourself under **Upload a version**.
2. Put a portrait illustration first in the gallery for the cover. Add a landscape illustration and representative scene stills
   with alternative text. PNG, JPEG, WebP and [simple SVG drawings](media.md#svg-graphics) work.
3. Check each version with its **Private preview**. Reading progress in previews is temporary.

### Publish the story and its excerpts

1. Under **Versions**, choose the one that goes live. In **Explore excerpts**, check the declaration, duration, advisory and destination. Create a
   draft, then use **Preview excerpt** and **Continue reading** to test the actual handoff. This opens the matching private
   version and leaves your regular bookmark alone.
2. Choose who can open it and publish the story. Only excerpts of a public story can appear in Explore. If an
   excerpt has mature themes, give the story [that label](#content-label) too. An excerpt shares likes and discussion with its parent.
3. Mark **Reviewed for publication** on each sample you checked. Use **Publish excerpt** and confirm its destination. To publish
   several, mark each reviewed draft, then confirm **Publish selected**. Check the result beside each slug. After a partial
   failure, only unchanged failed revisions remain selected. Inspect changed items again before retrying.

Withdrawing an excerpt keeps its revisions. Retiring an unused slot permanently removes its revisions and reserves its slug.

**Declared** counts entries in the current version. **Draft** counts current revisions awaiting publication and **Live** counts available published excerpts. **Blocked** explains constraints such as a private parent, a changed version or an advisory. A blocked draft still uses one of the 20 slots. Keep the slugs and scene IDs when you update. After publishing another version, review and publish its excerpts again.

For scoped API publishing and operator controls, see [Story publications](story-publications.md).

## 1. Create the game

Open **Creator studio** and choose **Game** under **Create**. On a phone, tap **+ Create** to jump to the form.

Its **Title**, the name players see, is enough: everything else comes later, on the game's own page.

A new game is a private draft: nobody but your workspace's editors can see it. Its page opens with **Publish this
game**, a list of what is left to do; each step opens the tab where you do it.

## 2. Package your build

A package is a ZIP of your game's web export. Ayrport starts the game from its `index.html`, which must be in one of
two places:

- at the top of the ZIP, or
- inside the ZIP's only folder, with everything else in that folder too. This is what you get when you zip the export
  folder itself, as **Compress** in macOS's Finder or **Send to > Compressed (zipped) folder** in Windows do.

The top-level `__MACOSX` folder that Finder adds to a ZIP is ignored when locating the game.
The desktop uploader still checks those entries and uploads the original ZIP, including its metadata.
From a terminal:

```bash
cd build              # the folder with index.html
zip -r ../my-game.zip .
```

A web game needs no manifest. To record which engine made it, add `ayrport-game.json` beside `index.html`:

```json
{"schemaVersion":2,"runtime":"web","entrypoint":"index.html","engine":"phaser"}
```

`engine` is a description; it changes nothing else. The [Godot add-on](engines.md#godot) writes this file into
Web exports for you.

Make sure your build:

- **bundles everything it needs**: scripts, styles, images, audio, fonts and WebAssembly, loaded with relative URLs
  (`assets/level1.json`, not `/assets/level1.json` or a CDN). A game can only load files from its own package: requests
  to other servers are blocked.
- **is single-threaded**. Godot: export with the Web template without threads. Exports that need
  `SharedArrayBuffer` don't run. The [engine guide](engines.md) has the export settings for Unity, Godot, Phaser,
  Defold, Construct and GameMaker.
- **keeps its files uncompressed** inside the ZIP (the ZIP's own compression is fine). Ayrport compresses every
  release for browsers itself; pre-compressed `.gz` or `.br` files that need special server headers don't work.
- stays within **256 MiB zipped, 512 MiB unpacked and 2,000 files** (your workspace may have a lower upload limit).

Games run in a frame that allows scripts, their own storage and pointer lock. Camera, microphone, location, pop-ups and
navigating the whole page are not available.

To keep players' progress, scores or multiplayer rooms, use the optional
[game services SDK](engines.md#game-services). Ayrport adds it to a build that loads it without having it.

## 3. Upload it

On the game's page in the studio, open **Versions** and choose your ZIP under **Upload a version**. You may give it a **Version number**
such as `1.4.0`, up to 40 characters, shown in the studio and on the game's page. Then
select **Upload version**. The upload shows its progress, then Ayrport checks the package in an isolated processor.
This takes a few seconds for a small game and up to a minute or two for a large Godot export. You can leave the page:
**Notifications** says when the version is ready, or why it was refused.

A ZIP that passes becomes a **version** of the game. While the game is unpublished, the newest version is the one that will go
live, provided no moderator hides the game and the uploader still has publishing rights. A [published game](#ship-an-update) keeps
the version you published until you publish another one. If the check fails, see [If the upload fails](#if-the-upload-fails).

### Upload a ZIP in parts

If a proxy limits request size, use a [personal API key](contracts.md#api-keys) with Read and Write.
Send the bearer key on each request. Get the workspace ID from `GET /api/api-keys/current`.
All paths below are relative to `/api/workspaces/{workspaceId}/games/{gameId}`.

1. Split the **finished ZIP** into up to 64 nonempty byte ranges of at most 8 MiB each.
   Send each range to `POST upload-parts` as raw `application/octet-stream`. Check the returned
   `bytes` and lowercase `sha256` against that range and retain its `partId`. You can send 20 parts
   per minute. If a response is lost, resend just that range and keep the new ID.
2. Within one hour, send `POST upload-parts/complete` as `application/json` with the distinct
   `partIds` in ZIP order, the lowercase SHA-256 of the whole ZIP in `sha256` and an optional
   `version`. Parts belong to the same person, workspace and game. The full ZIP must meet all
   normal size and validation limits. Completions share the five-per-minute upload limit.
3. HTTP 202 includes the upload record. Poll `GET uploads/{id}` until it is ready or failed.
   If the response was lost, repeat the identical completion request to retrieve the original
   upload. Retry a 409 `upload-in-progress` or a 503 `uploads-busy` after a short delay. If it
   persists, check the game's versions before sending a new set of parts.

A missing or expired part, wrong order or mismatched digest is refused.
Successful completion removes the temporary parts. Cleanup workers remove abandoned parts
independently of what happens to old versions. As with a single ZIP, the upload never publishes the game.

### Upload from a build pipeline

Make a [personal API key](agents.md#api-keys) with Read and Write for the workspace that owns the game,
and add Publish if the pipeline should switch live games to the new version. Store it as the CI secret
`AYRPORT_API_KEY`, and set `AYRPORT_GAME` to the game ID at the end of its studio URL. Download the
**Pipeline uploader** from Creator studio (`/sdk/ayrport-upload.mjs` on your Ayrport) and run it with
Node.js 20 or later, replacing the app address and build details.

```sh
node ayrport-upload.mjs \
  --url https://ayrport.example.org --game "$AYRPORT_GAME" \
  --version 1.4.0 --notes-file release-notes.md dist/game.zip
```

The script waits for validation. Preview the new version before you publish it in the studio.
Adding `--activate` publishes the new version of a live game at once. It does not publish an offline game.
The key acts as you: it stops working when you leave the workspace, when it expires or when you revoke it.

## 4. Try the private preview

Select **Open private preview** to play the game as players will, on its own origin. **Copy preview link**
copies a link to it for other workspace editors. To test another version, or any version once the game is live,
choose **Private preview** under it in **Versions**.

Try the game in each browser you support. Previews have separate scores, achievements and rooms and don't count
as plays. **Saves and preferences are shared** between previews and the published game, for the same
signed-in player. Use a separate editor account or a dedicated test slot to avoid overwriting real progress.

## 5. Describe the game

Under **Details**, edit the title and description. Choose the **Labels** that fit, such as a genre: people browse by them, and
whoever runs this Ayrport decides [which there are](labels.md). Select the devices the game supports under **Play with**,
and explain the controls. The rest is under **More details**. Choose a **Player shape** that fits your build. Under **Tags**, add up to 10 words people might
search for that aren't in the title or description, such as the usual name for this kind of game. Tags appear on the game's page.
**Color of its page** is the color behind the title on its page and on Home. **Suggest from the cover** offers a few that fit your
cover, or pick your own; the words on it are black or white, whichever is easier to read. Without one it is gray.
**Save** appears at the bottom of the page while something isn't saved. If the listing changed while you were editing,
**Keep my edits** carries your changed fields over to the latest listing. Check who can open it
again before saving. **Discard my edits** restores the latest listing.

Beside them, under **Logo and gallery**, add a logo and up to eight images ([media](media.md)). If your game uses the
[SDK](engines.md#game-services), configure **Scoreboards** and **Achievements** under **Scores**, with the keys the
game uses. Players' scores count only on boards that are there; scoring in your private preview adds the ones that are missing.
To [automate this setup](agents.md#set-up-a-game-from-a-script), use a personal API key with
Read and Write. A published game also requires Publish.

Before selecting **Works on phones**, check the game with touch controls in both orientations. On phones the
game opens at the available screen size. Players can open the edge tab and select your chosen frame
with the ratio button.

### Support link

Under **More details**, add one **Support link**: an address of your own, such as a page for tips or a shop. The title's page links to it as
**Support the creator on** the name of that site, and opens it in a new tab. It has to be a full address that starts with
`https://`. Ayrport takes no share and isn't part of what happens there. Someone who reports the title reports the link
too.

### Content label

Under **Audience suitability**, say who the game or story is for:

- **General audience**: anyone can open it. Content notes are optional, for example for flashing lights.
- **Mature themes**: say in the content notes what to expect, without giving away the ending. People see only the title and
  these notes until they choose to open it, and again when you change the notes. The catalog lists it only for people who
  turn on **Include titles with mature themes**, and Explore only for those who turn on **Mature themes** in their settings.
  Recommendations and link previews leave it out.

Keep covers, titles and descriptions suitable for everyone. Material that needs a verified age can't be published.

## 6. Set the price and who can open it

Under **Details, price and audience**, a game is **Free** or **Paid**, where [titles can be sold](creator-marketplace.md). A paid game has a price, and everyone
can find it. For a free one choose **Who can open it**. A draft is private to your workspace's editors until you publish it, whatever you choose
here. These choices apply within the installation's [access settings](configuration.md#what-people-can-do-here).
If the operator requires sign-in, even public and unlisted games require an account.

| Who can open it | What that means |
|---|---|
| Everyone | Everyone, signed in or not |
| Anyone with the link, not listed | Anyone with the link, signed in or not. The title is in no list, search or recommendation |
| Your team | Every member of the team that owns the game (a Team workspace only) |
| Only people you invite | Invited players and workspace editors |

Use **Anyone with the link** for a playtest: publish, choose **Copy link** and send it to whoever should try the game. They can
comment on its page. Anyone who can browse this installation and gets the link can open it.
Sharing the link can reveal its title, description and cover in a [link preview](contracts.md#public-pages).
Choose **Only people you invite** if only invited players should have access.

For **Only people you invite**, the **People with access** section invites an email address. It gets an email with a link, which
you can also send yourself. Whoever signs in with that verified address and opens the link can play, until the end date you
chose, if any. Ayrport never tells you whether someone with that address has an account. Remove a person, or withdraw an
invitation, at any time. Withdrawing a pending link stops it from being used.
A link that isn't used within seven days expires. The person can then ask for a new one on their **Shared with you**
page. You get a notification, and **Renew** beside their address makes the same link work for seven more days.
Ayrport deletes an address 30 days after its invitation or its access ended.
Removing a player ends that direct grant. Workspace editors retain access through their role.

On a live game a change of the price, or of who can open it, takes effect as soon as you save it, and Studio asks first. The game stays
live. To make it private again, take it offline.

Check the version and the details before publishing. Changes to a live game's
[details](contracts.md#live-details) take effect as you save them, including descriptions, controls,
images and achievements. They don't wait for a new version.

## 7. Publish

**Publish this game** names the version it will go live with, what it costs and who can open it, or
says what is missing. Select **Publish game**: it saves what you changed on the page too. If another editor or upload changed the game meanwhile, check it again
and preview the new version before publishing. The game goes live immediately and public games appear in the
catalog. The top of the game's page then has **View live game**, **Copy link** and what you
can set up next. Players still need access. A link to a public game shows its title, description and first picture
wherever you post it, and search engines can find its page.

**Copy embed code** puts a card of a public title on your own site or blog: its picture, name and description, and a
button that opens it here. The game itself doesn't run on the other site. Paste the code where the page takes HTML, and
change `width` and `height` to fit. A title with mature themes has no card. When you take the title offline, the card
says that it isn't available.

Team members can also choose the team at the top of **Studio** and search **Games** to find its shared games alongside
public results.

**Notifications**, the bell in the bar at the top, has the comments that players leave on your team's titles, replies to your own, your
finished uploads and what a moderator hid. A red dot on it says that something is new since you last looked. Comments, replies
and requests for a new invitation that you haven't seen after ten minutes also come by email, all of them in one. After an
email the next one comes a day later, or an hour later when you looked since. Your account's email settings turn them off.

The **Statistics** tab of a title's studio page has the last 7 or 30 days: its plays, reads, views or listens, how many signed-in people
came and came back, where they came from, their devices, and how each version did. A game and a story also have how long they were on
the screen, and a game its load times and where its scripts failed. Statistics count, and never say who it was. A poem or graphic counts
when it was open for three seconds, and a track when somebody plays it. Previews, samples and excerpts don't count.

**Game jams** are at `/jams`, and the one that is on is also at the top of **Games**. Make a new game for its theme, publish it for
everyone and choose **Enter** on the jam's page before the deadline. A workspace has one entry, which you can change until then.
Everyone who is signed in can vote for three games of others, and the result shows when the voting ends.

**Take game offline** stops new launches and file requests; publish it again whenever you like.

When a [moderator hides](workspaces.md#moderation) your game, it is offline and can't be changed, published or deleted.
Its studio page links to the decision, where you can appeal. When they show it again, it is back as it was. If your workspace loses its
publishing right, restore that right and publish again. Players keep their cloud saves either way.

## Ship an update

Upload a new ZIP the same way. A published game keeps the version that is live. The top of its page in the studio says that a newer
version is saved but not live.

1. Try it: **Private preview**, under the new version in **Versions**, plays it for your workspace's editors only.
2. Select **Publish this version**. Everyone who opens the game from then on gets it. Somebody who is playing keeps
   the version they started until their session expires or you delete that version. Keep the old one
   available while those players finish.

To go back, choose an older version and publish it the same way.

**Delete version** frees space. The version that is live can't be deleted. Your operator may also set how long
unused versions are kept: check the date in the studio. **Download** makes a ZIP of the accepted
game files, so the archive can differ from your upload.

To update the SDK, replace the bundled script or Godot add-on, rebuild your game and upload a new version. A build without the
script gets Ayrport's current one. Existing versions keep the code they came with.

Each version can have a number and a text on **what's new**, plain text of up to 2,000 characters. Set
the number when you upload, and change either under **Versions** with **Edit number and notes**.
Players see them under "What's new" on the game's page. A change to the live version shows there immediately.

## Publish gamelets

Gamelets are short challenges built into the same game players can open from **Explore**.
Each game has up to 20 slots, including private drafts. Multiple revisions share a slot.
Likes and comments belong to the full game and appear across all its gamelets.

1. Implement the [gamelet bridge](gamelets.md) in your game’s main entry point. When given a
   gamelet slug, enter that challenge immediately. Test touch and keyboard controls.
2. In the game package, declare each challenge in the `gamelets` array in `ayrport-game.json`.
   Each declaration supplies a permanent slug, title, objective and duration. An optional
   `achievementId` can award an existing game achievement on a signed-in player's first win.
3. Upload the version and publish it, or keep the game a draft while you try. In **Creator studio**, open the game's **Gamelets** tab
   and check the declared entries.
4. Select **New gamelet**, choose an unused entry and **Save draft**. For an existing slot,
   select that gamelet and choose **New revision**. Studio reads the details from the version.
5. Choose **Preview** to play privately. Preview never awards progress or achievements.
   When the game has **Public** access, select **Publish revision** and confirm.
   **Open in Explore** opens the challenge.

When changing a challenge, keep its slug and publish the updated version of the game. Preview it again
before publishing a new revision. Removing an entry or changing its details can take an
incompatible revision offline.

**Disable gamelet** takes it offline and keeps the revisions. **Delete gamelet** permanently
removes its revisions and frees the slot. Its slug stays reserved.

## Delete a game

An Owner or Admin can delete a game at the bottom of its **Details** in the studio: type its title to confirm, then
select **Delete game**. The game goes offline for everyone at once; its versions and images are removed,
and its shares and invitations end. Players keep their cloud saves. A deleted game no longer counts against your workspace's
limit on games. A game that a moderator hides can't be deleted until they show it again. Deleting can't be undone.

## If the upload fails

Some uploads are refused before Ayrport checks them, and the studio says why at once:

| Code | What to change |
|---|---|
| `upload-too-large` | The ZIP is over 256 MiB or your workspace's upload limit. See [`package-too-large`](#package-too-large) |
| `zip-required`, `empty-upload` | Choose the ZIP file itself, not an empty one or another kind of archive |
| `invalid-request` | The version is one line of at most 40 characters, without control characters |
| `publishing-plan-required` | Your workspace can't publish right now ([publishing rights](workspaces.md#publishing-rights)) |
| `title-hidden` | A moderator hides the game; it takes no new versions until they show it again |
| `uploads-unavailable` | Your Ayrport has no storage or package processing configured: tell its operator |

Every other problem is found by the check. The studio then explains it under **Upload a version**, with what to change
and a link to its section below; the [upload script](#upload-from-a-build-pipeline) prints the same
explanation and the code. Fix the package and upload it again.

### `package-not-zip`

The file isn't a ZIP archive Ayrport can read, or the archive is damaged. Compress your export as a standard `.zip`
(not `.rar`, `.7z` or `.tar.gz`), and if you made the ZIP yourself, make it again.

### `package-too-large`

The ZIP is over 256 MiB. Leave out source files, unused assets and debug symbols, and compress large audio and video.
Your workspace may also have a lower upload limit, which the upload is refused for at once (`upload-too-large`).

### `package-expands-too-large`

The game is over 512 MiB once unzipped. Remove files the game doesn't load, and use compressed formats for textures,
audio and video.

### `package-too-many-files`

The ZIP has more than 2,000 files, or more than 4,000 entries counting folders. Pack small assets together (a texture
atlas, an audio sprite or your engine's data file) and leave out files the game doesn't load.

### `package-unsafe-path`

A path in the ZIP starts with `/`, contains `..`, a backslash, a colon or a control character, or is too long. A path
may have 512 characters and 900 bytes, and each name in it 255 bytes: a letter of the Latin alphabet is one byte, a
Chinese or Japanese character three. Make the ZIP again from the export folder with your system's or your engine's ZIP
tool, and rename any file with a long name, a backslash or a colon in its name.

### `package-duplicate-path`

Two entries have the same path, or paths that differ only in upper and lower case (`Logo.png` and `logo.png`), or a
file has the same name as a folder. Rename one of them: every path must be unique whatever its case.

### `package-link`

The ZIP holds a symbolic link or another special file. Put a copy of the real file in its place and make the ZIP
again.

### `package-missing-index`

There is no `index.html` where Ayrport looks for it: at the top of the ZIP, or inside its only folder. Name your web
export's start page `index.html`, in lowercase, and see [Package your build](#2-package-your-build).

### `package-index-in-subfolder`

`index.html` is inside a folder that has other files or folders beside it at the top of the ZIP, so Ayrport can't
tell which folder is the game. Zip the contents of the folder that holds `index.html`, or that folder alone.

### `package-invalid-manifest`

`ayrport-game.json` isn't valid JSON, isn't a version 2 manifest, or declares a
[gamelet](gamelets.md) or [story excerpt](story-publications.md) that breaks its rules. Correct the declaration. A build
that declares neither doesn't need the file: delete it, or make it exactly
`{"schemaVersion":2,"runtime":"web","entrypoint":"index.html"}`, with an optional `"engine"`.

### `package-reserved-name`

The ZIP has a file at a path Ayrport keeps for itself: `release-inventory.json`, `package-rejection.json`,
`__launch` or `__session` at its top, or anything at or under `__gamelet`, `api`, `mcp`, `health` or
`.well-known/oauth-protected-resource` at the root. Ayrport writes the first two itself and answers the rest
before your game sees them. Rename or move those files.

### `invalid-package`

The package failed a check not listed above. Make sure it is a web export with `index.html` where Ayrport looks for
it, then upload it again; if it keeps failing, tell your Ayrport's operator.

### `processing-failed`

Ayrport couldn't finish checking the package: the check timed out or stopped. This is usually temporary, so upload
it again in a few minutes.

### `retained-quota-exceeded`

The new release would take your workspace past its storage for releases. Remove releases you no longer need (or
delete games you no longer publish), then upload again.

### `upload-expired`

The upload waited too long to be checked, usually because Ayrport was busy or its processor was unavailable. Upload
it again; if it keeps happening, tell your Ayrport's operator.

### `game-retired`

The game was deleted while its upload waited. Create a new game to upload this build.

## Try it with the sample game

Rocket Run demonstrates cloud saves, scores, rooms and live events. Download the **Sample game** from Creator studio,
upload the ZIP as it is and follow the steps above. In the private
preview, catch the rocket ten times and restart. The optional services panel lets you test cloud saves, and **Submit score** there makes
the game's scoreboard, `rockets`.
