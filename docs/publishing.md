---
title: Publish a multimedia artifact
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

Your release must run as static files in a browser. Export source projects to the web first.

If you use an assistant such as ChatGPT, Claude or Gemini, it can also
[make the game or story and save it](agents.md#from-a-chat-to-ayrport) as a private draft.

## Publish a story

[Publish a branching story](story-publications.md) walks through editable scenes,
narration and a reading excerpt. Poems, galleries, films and music use the same
[Studio workflow](native-studio.md). A single release can combine these.
Use the [multimedia guide](artifacts.md) for launch actions and category slugs.

## 1. Create the game

In **Studio**, select your workspace and start a draft. All media use the same title.
An editable Studio project can start from **Start blank** or **Examples**. Save the draft,
test it and choose **Save version** to package the tested build. If you already have a
finished site, choose **Upload ZIP** on the creation form or upload a version from Manage.

## 2. Package your build

Place `index.html` and all its dependencies in a clean directory. From the repository
root, run the following with a separate output path.

```sh
python3 -I tools/artifacts/artifact.py pack examples/artifacts/the-last-ferry --out ferry.zip
python3 -I tools/artifacts/artifact.py check ferry.zip
```

The root also needs `ayrport-game.json`. For example, this declares a playable game with a request for saves.

```json
{"schemaVersion":3,"runtime":"web","entrypoint":"index.html","action":"play","categories":["game"],"capabilities":["progress"]}
```

Use the [CLI](../tools/artifacts/README.md) to package an existing directory or single supported
file. It can add a minimal declaration. Inspect the ZIP before sharing, especially when the source
contains private material.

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
[game services SDK](engines.md#game-services). Include the SDK script in the release ZIP.

## 3. Upload it

On the game's page in the studio, open **Versions** and choose your ZIP under **Upload a version**. You may give it a **Version number**
such as `1.4.0`, up to 40 characters, shown in the studio and on the game's page. Then
select **Upload version**. The upload shows its progress, then Ayrport checks the package in an isolated processor.
This takes a few seconds for a small game and up to a minute or two for a large Godot export. You can leave the page:
**Notifications** says when the version is ready, or why it was refused.

A ZIP that passes becomes a verified **version**. Review its release ID and active status.
A published title keeps its live version until you explicitly switch releases. If the check fails,
see [If the upload fails](#if-the-upload-fails). External HTTP clients must supply
`Ayrport-Release-Schema: 3`. See [the API](artifact-api.md#building-a-version).

### Upload a ZIP in parts

If a proxy limits request size, use a [personal API key](contracts.md#api-keys) with Read and Write.
Send the bearer key on each request. Get the workspace ID from `GET /api/api-keys/current`.
All paths below are relative to `/api/workspaces/{workspaceId}/works/{workId}`.

1. Split the **finished ZIP** into up to 64 nonempty byte ranges of at most 8 MiB each.
   Send each range to `POST upload-parts` as raw `application/octet-stream`. Check the returned
   `bytes` and lowercase `sha256` against that range and retain its `partId`. You can send 20 parts
   per minute. If a response is lost, resend just that range and keep the new ID.
2. Within one hour, send `POST upload-parts/complete` with `Ayrport-Release-Schema: 3` and `Content-Type: application/json`. Put the distinct
   `partIds` in ZIP order, the lowercase SHA-256 of the whole ZIP in `sha256` and an optional
   `version` in the body. Parts belong to the same person, workspace and game. The full ZIP must meet all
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
**Color of its page** is the color behind the title on its page. **Suggest from the cover** offers a few that fit your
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
says what is missing. Select **Publish artifact**: it saves what you changed on the page too. If another editor or upload changed the game meanwhile, check it again
and preview the new version before publishing. The game goes live immediately and public games appear in the
catalog. The top of the game's page then has **View live game**, **Copy link** and what you
can set up next. Players still need access. A link to a public game shows its title, description and first picture
wherever you post it, and search engines can find its page.

**Copy embed code** puts a card of a public title on your own site or blog: its picture, name and description, and a
button that opens it here. The game itself doesn't run on the other site. Paste the code where the page takes HTML, and
change `width` and `height` to fit. A title with mature themes has no card. When you take the title offline, the card
says that it isn't available.

Team members can also choose the team at the top of **Studio** and search **Discover** to find its shared games alongside
public results.

**Notifications**, the bell in the bar at the top, has the comments that players leave on your team's titles, replies to your own, your
finished uploads and what a moderator hid. A red dot on it says that something is new since you last looked. Comments, replies
and requests for a new invitation that you haven't seen after ten minutes also come by email, all of them in one. After an
email the next one comes a day later, or an hour later when you looked since. Your account's email settings turn them off.

The **Statistics** tab shows aggregate activity for a full title. Tests and public samples do
not count as full launches. See [play reports](contracts.md#plays) for measurements and retention.

**Game jams** are at `/jams`, and the one that is on is also at the top of **Discover**. Make a new game for its theme, publish it for
everyone and choose **Enter** on the jam's page before the deadline. A workspace has one entry, which you can change until then.
Everyone who is signed in can vote for three games of others, and the result shows when the voting ends.

**Take artifact offline** stops new launches and file requests; publish it again whenever you like.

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

To update the SDK, replace the bundled script or Godot add-on, rebuild your game and upload a new version. Existing versions
keep the code they came with.

Each version can have a number and a text on **what's new**, plain text of up to 2,000 characters. Set
the number when you upload, and change either under **Versions** with **Edit number and notes**.
Players see them under "What's new" on the game's page. A change to the live version shows there immediately.

## Publish gamelets

A gamelet is a free playable preview. The same release can also contain clips, illustrations and
reading excerpts. Place each preview's page in `previews/{slug}/` and declare the
slug, the mode and any files that it [shares with the full title](gamelets.md#share-files-with-the-full-title) in `ayrport-game.json`. In Manage, use **Previews** to review the exact revision.
Approvals are release-specific. Follow [preview publication](gamelets.md#publish) and
[paid release checks](paid-artifacts.md#review-before-sale) before switching versions.

## Delete a game

An Owner or Admin can delete a game at the bottom of its **Details** in the studio: type its title to confirm, then
select **Delete game**. The game goes offline for everyone at once; its versions and images are removed,
and its shares and invitations end. Players keep their cloud saves. A deleted game no longer counts against your workspace's
limit on games. A game that a moderator hides can't be deleted until they show it again. Deleting can't be undone.

## If the upload fails

Some uploads are refused before Ayrport checks the file, and the studio says why at once:

| Code | What to change |
|---|---|
| `upload-too-large` | The file is over 256 MiB or your workspace's upload limit. See [`package-too-large`](#package-too-large) |
| `file-type-required`, `empty-upload` | Choose the `.ayr` file itself, not an empty one or another kind of archive |
| `publishing-plan-required` | Your workspace can't publish right now ([publishing rights](workspaces.md#publishing-rights)) |
| `title-hidden` | A moderator hides the title; it takes no new versions until they show it again |
| `uploads-unavailable` | Your Ayrport has no storage or package processing configured: tell its operator |

Every other problem is found by the check. The studio then explains it, with what to change and a link to its section below. Fix the
file and upload it again.

### `package-refused`

The file breaks a rule of the Ayrport format. The message names the rule and the place in the file, such as `/title` in its
`ayr.json` or the name of a file. `ayrport check` says the same on your computer, with what to change.

### `package-damaged`

A file isn't what the contents list says of it: its size or its SHA-256 differs. Something changed it after it was packed, or a part
got lost on the way. Pack the work again and upload that.

### `package-other-format`

The file follows a version of the Ayrport format that this Ayrport doesn't know. Pack it again with the current tools. If you did,
your Ayrport may need an update: tell its operator.

### `package-too-large`

The file is over 256 MiB, or has over 512 MiB or 2,000 files once it is unpacked. Leave out what the work doesn't load, pack small
assets together (a texture atlas, an audio sprite or your engine's data file), and compress large audio and video.
Your workspace may also have a lower upload limit, which the upload is refused for at once (`upload-too-large`).

### `package-private-file`

A file has the name of something that is usually private: a key or certificate (`.pem`, `.key`, `.p12`), a file of passwords
(`.env`, `credentials.json`, `secrets.txt`), a database (`.sqlite`), a source map (`.js.map`, `.css.map`) or a folder such as
`.git` or `node_modules`. The message says which one. Everybody who can open the title can download each of its files, so
leave it out. If it is something else that the work needs, rename it.

### `package-other-work`

You uploaded the file for a certain title, and its `id` is that of another work. Upload it without choosing a title: the `id` then
finds the right one, or makes a new one. If it is a version of this title, give it the `id` that the versions before have.

### `package-remix`

The title was made from somebody else's project. What it may use of that is written down with the project, so its versions are made
from it in Studio, not from a file.

### `package-version-exists`

The title has a version with this number, with something else in it. Give the file a higher `version`. That is also so when you
deleted that version, because people may still have it. The same file again is no problem: it is the version that is there.

### `invalid-package`

The result of the check wasn't what it should be for this file. Upload it again; if it keeps failing, tell your Ayrport's operator.

### `processing-failed`

Ayrport couldn't finish checking the file: the check timed out or stopped. This is usually temporary, so upload
it again in a few minutes.

### `retained-quota-exceeded`

The new version would take your workspace past its storage. Remove versions you no longer need (or delete titles you no longer
publish), then upload again. A source part in the file counts too.

### `title-limit`

The file would be a new title, and your workspace has as many as its plan allows. Delete one you no longer need, or change the plan,
then upload again. If it is a version of a title that you have, give it the `id` of that title.

### `publishing-ended`

The workspace's plan ended, or your role changed, before the upload was checked. Once you can publish in the workspace
again, upload it again.

### `upload-expired`

The upload waited too long to be checked, usually because Ayrport was busy or its processor was unavailable. Upload
it again; if it keeps happening, tell your Ayrport's operator.

### `work-retired`

The title was deleted, or a moderator hid it, while its upload waited. A deleted title gives its `id` back: upload the file without
choosing a title, and it becomes a new one. A hidden title takes versions again once a moderator shows it.

## Try it with the sample game

Rocket Run demonstrates cloud saves, scores, rooms and live events. Download the **Sample game** from Creator studio,
upload the ZIP as it is and follow the steps above. In the private
preview, catch the rocket ten times and restart. The optional services panel lets you test cloud saves, and **Submit score** there makes
the game's scoreboard, `rockets`.
