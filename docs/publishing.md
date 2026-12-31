---
title: Publish a game, story or picture
description: "Make an .ayr file of a game or story, upload it, preview it, choose an audience and publish updates."
---

For illustrated and interactive work, go to [Publish a story](#publish-a-story). When an upload is refused, find its
message under [If the upload fails](#if-the-upload-fails).

This guide takes a browser game from a folder of built files to a published game in Ayrport's **Creator studio**. What you upload is one
`.ayr` file, which also plays outside Ayrport. It works the same for stories, music and pictures, and for plain HTML, Godot and any engine that
exports to the web. To try it without a game
of your own, use the sample game at the [end of this page](#try-it-with-the-sample-game).

- [Before you start](#before-you-start)
- [Publish a story](#publish-a-story)
- [1. Create the game](#1-create-the-game)
- [2. Make the file](#2-make-the-file)
- [3. Upload it](#3-upload-it)
- [4. Try the private preview](#4-try-the-private-preview)
- [5. Check its page](#5-check-its-page)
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

There are two ways, and both end in a version of a title:

- **You have a build or an `.ayr` file.** Go on with step 2. The upload itself makes the title: its name, description and cover come from the file.
- **You want to write it in Studio.** Start [from a template or from your files](native-studio.md), and choose **Save as a version** under **Publish**. Studio makes the file. Go on
  with step 4.

## 2. Make the file

An `.ayr` file is your folder with a contents list, `ayr.json`, that says what the work is: its title, description, credits, license, cover, who it is
for and how it is played. Everything on the title's page that is about the work comes from there. The [engine guide](engines.md#from-an-export-to-a-file)
has a first `ayr.json` to copy, and the [format](https://ayrport.org/format/) explains every member. The format's own command ([get it](https://ayrport.org/docs/)) makes and tries the file:

```sh
ayrport check my-game      # says what is missing or wrong, and how to change it
ayrport test my-game       # plays it and takes pictures
ayrport pack my-game
```

Godot's add-on exports an `.ayr` file directly, without the command.

Make sure your build:

- **has everything it needs**: scripts, styles, images, audio, fonts and WebAssembly, loaded with relative URLs
  (`assets/level1.json`, not `/assets/level1.json` or a CDN). A game can only load files of its own: requests to other servers are blocked.
- **is single-threaded**. Exports that need `SharedArrayBuffer` don't run. The engine guide has the settings for each engine.
- **isn't compressed by itself**. Ayrport compresses every version for browsers. `.gz` or `.br` files that need special server headers don't work.
- stays within **256 MiB as a file, 512 MiB unpacked and 2,000 files** (your workspace may have a lower upload limit).

Say in `content` who it is for: `everyone` or `mature`, with notes about what to expect. A file that says `unknown` can be uploaded and tried, but not
published. [Content label](#content-label) says what each means.

Keep the `id` in `ayr.json` for good. By it Ayrport knows that the next file is a new version of the same title. To keep progress, scores or
multiplayer rooms, name them in `uses` and call the [format's SDK](game-services.md).

Anybody who can open the title can get at each file in it, so leave out private notes, keys and sources that you don't want to give away.

## 3. Upload it

In **Studio**, choose **Upload a finished file** and your `.ayr` file. A new private title appears with what the file says. For the next version, open the title and
choose the file under **Upload a version** in **Publish**. Uploading it on the first page does the same, because the file has the title's `id`.

The upload shows its progress, then Ayrport checks the file in an isolated processor. This takes a few seconds for a small game and up to a minute or
two for a large Godot export. You can leave the page: **Notifications** says when the version is ready, or why it was refused.

A file that passes becomes a **version** with the number from its `ayr.json`. The same file again gives the version that is there already, and another file
with a number that the title already has is refused. A published title keeps its live version until you switch. If the check fails, see
[If the upload fails](#if-the-upload-fails).

### Upload a file in parts

If a proxy limits request size, use a [personal API key](contracts.md#api-keys) with Read and Write.
Send the bearer key on each request. Get the workspace ID from `GET /api/api-keys/current`.
All paths below are relative to `/api/workspaces/{workspaceId}`.

1. Split the **finished file** into up to 64 nonempty byte ranges of at most 8 MiB each.
   Send each range to `POST upload-parts` as raw `application/octet-stream`. Check the returned
   `bytes` and lowercase `sha256` against that range and retain its `partId`. If a response is lost, resend just that range and keep the new ID.
2. Within one hour, send `POST upload-parts/complete` with `Content-Type: application/json`. Put the distinct
   `partIds` in the file's order into the body and the lowercase SHA-256 of the whole file in `sha256`. Add `?work={workId}` when it has to
   be a version of that title. Parts belong to the same person and workspace. The full file must meet all normal limits.
3. HTTP 202 includes the upload. Poll `GET uploads/{id}` until its `status` is `Ready` or `Failed`.
   If the response was lost, repeat the identical completion request to retrieve the original
   upload. Retry a 409 `upload-in-progress` or a 503 `uploads-busy` after a short delay.

A missing or expired part, wrong order or mismatched digest is refused.
Successful completion removes the temporary parts, and Ayrport removes abandoned ones. As with a whole file, the upload never publishes the game.

### Upload from your computer or a build pipeline

`ayrport publish`, the format's command, sends a file and makes it the version that people get:

```sh
export AYRPORT_URL=https://ayrport.example.org    # your Ayrport
export AYRPORT_API_KEY=…                          # a CI secret in a pipeline
ayrport publish my-game.ayr
```

The key is a personal [API key](agents.md#api-keys) for the workspace that owns the title, with Read, Write and Publish. It acts as you: it stops working
when you leave the workspace, when it expires or when you revoke it. The command takes it only from the variable, and refuses an address that isn't
`https` unless it is this computer.

- The first file with an `id` makes a new title, which is private until you say who can open it: add `--to public`, `--to unlisted` or `--to team`, or
  choose in Studio. Every later file with that `id` is a new version, and `--to` isn't needed again.
- `--draft` only uploads: [try the version](#4-try-the-private-preview) and publish it in Studio. For that, the key needs no Publish.
- The command waits until Ayrport has checked the file. It ends with 0 when all is done, and `--json` writes the result for a script.

## 4. Try the private preview

Select **Open private preview** to play the game as players will, at an address of its own. **Copy preview link**
copies a link to it for other workspace editors. To test another version, or any version once the game is live,
choose **Private preview** under it in **Versions**.

Try the game in each browser you support. Previews have separate scores, achievements and rooms and don't count
as plays. **Saves and preferences are shared** between previews and the published game, for the same
signed-in player. Use a separate editor account or a dedicated test slot to avoid overwriting real progress.

## 5. Check its page

**What the file says** in Studio shows what people read on the title's page: title, description, credits, license, controls, languages, content notes and
accessibility. Ayrport shows all of it as the maker's own statement and changes nothing. To change it, change `ayr.json`, raise its `version` and
upload the file again, or [change it in Studio](native-studio.md).

The rest belongs to Ayrport, and you set it in Studio at any time:

- **Labels**, such as a genre: people browse by them, and whoever runs this Ayrport decides [which there are](labels.md).
- **Logo and gallery**: a logo and up to eight images besides the cover ([media](media.md)).
- **Explore previews**: which of the file's [previews](gamelets.md) Explore shows. All of them do, until you turn one off.
- **Download**, [off at first](#let-people-download-it), the price and [who can open it](#6-set-the-price-and-who-can-open-it).

Boards and achievements come from the file too. Under **Scores** you see them, and can empty a board.
**Save** appears at the bottom of the page while something isn't saved. If somebody else changed the title while you were editing,
**Keep my edits** carries your changes over to the latest state. **Discard my edits** takes that state as it is.

### Let people download it

Turn on **Download** to let everyone who can open the title take its `.ayr` file along and play it anywhere, also offline. It is the live version, without
the `source/` folder if the file has one. What people may do with it is what the `license` in your `ayr.json` says. Without a license it is
for their personal use. A title for sale can't be downloaded.

### Support link

Add one **Support link**: an address of your own, such as a page for tips or a shop. The title's page links to it as
**Support the creator on** the name of that site, and opens it in a new tab. It has to be a full address that starts with
`https://`. Ayrport takes no share and isn't part of what happens there. Someone who reports the title reports the link
too.

### Content label

`content` in `ayr.json` says who the game or story is for:

- **`everyone`**: anyone can open it. Notes are optional, for example for flashing lights.
- **`mature`**: say in the notes what to expect, without giving away the ending. People see only the title and
  these notes until they choose to open it, and again when a version changes the notes. The catalog lists it only for people who
  turn on **Include titles with mature themes**, and Explore only for those who turn on **Mature themes** in their settings.
  Recommendations and link previews leave it out.

Keep covers, titles and descriptions suitable for everyone. Material that needs a verified age can't be published.

## 6. Set the price and who can open it

A game is **Free** or **Paid**, where [titles can be sold](creator-marketplace.md). A paid game has a price, and everyone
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
[details](contracts.md#publication) take effect as you save them, such as labels, pictures and the download. What the file says
changes with the version.

## 7. Publish

**Publish this game** names the version it will go live with, what it costs and who can open it, or
says what is missing. Select **Publish**: it saves what you changed on the page too. If another editor or upload changed the game meanwhile, check it again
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

**Take offline** stops new launches and file requests; publish it again whenever you like.

When a [moderator hides](workspaces.md#moderation) your game, it is offline and can't be changed, published or deleted.
Its studio page links to the decision, where you can appeal. When they show it again, it is back as it was. If your workspace loses its
publishing right, restore that right and publish again. Players keep their cloud saves either way.

## Ship an update

Raise `version` in `ayr.json`, say in `changes` what is new and upload the new file the same way. A published game keeps the version that is live. The top of its page in the studio says that a newer
version is saved but not live.

1. Try it: **Private preview**, under the new version in **Versions**, plays it for your workspace's editors only.
2. Select **Publish this version**. Everyone who opens the game from then on gets it. Somebody who is playing keeps
   the version they started until their session expires or you delete that version. Keep the old one
   available while those players finish.

To go back, choose an older version and publish it the same way.

**Delete version** frees space. The version that is live can't be deleted. Your operator may also set how long
unused versions are kept: check the date in the studio. **Download** gives you the version's file with everything that was in it.

To update the SDK, replace the script or the Godot add-on in your game, make the file again and upload it. Existing versions
keep the code they came with.

Players see the number and `changes` under "What's new" on the game's page. Their progress goes on with the new version. Read
[what a new version must keep](game-services.md) before you change what your game saves.

## Publish gamelets

A gamelet is a free playable [preview](gamelets.md). The same file can also have excerpts of stories, pictures or music. Name each in `previews`
of your `ayr.json`: they are part of the work and start it at another place. Explore shows them as soon as the title is public. In Studio, try each under
**Explore previews** and turn off those that you don't want there. A [title for sale](gamelets.md#titles-for-sale) has a few more rules.

## Delete a game

An Owner or Admin can delete a game at the bottom of **Publish** in the studio: type its title to confirm, then
select **Delete game**. The game goes offline for everyone at once; its versions and images are removed,
and its shares and invitations end. Players keep their cloud saves. A deleted game no longer counts against your workspace's
limit on games. A game that a moderator hides can't be deleted until they show it again. Deleting can't be undone.

## If the upload fails

Some uploads are refused before Ayrport checks them, and the studio says why at once:

| Code | What to change |
|---|---|
| `upload-too-large` | The file is over 256 MiB or your workspace's upload limit. See [`package-too-large`](#package-too-large) |
| `file-type-required`, `empty-upload` | Choose the `.ayr` file itself, not an empty one or another kind of archive |
| `publishing-plan-required` | Your workspace can't publish right now ([publishing rights](workspaces.md#publishing-rights)) |
| `title-hidden` | A moderator hides the game; it takes no new versions until they show it again |
| `uploads-unavailable` | Your Ayrport has no storage or processing configured: tell its operator |

Every other problem is found by the check. The studio then explains it under **Upload a version**, with the place in the file and the rule of the format
that it is about, and a link to its section below. The [command](#upload-from-your-computer-or-a-build-pipeline) prints the same
explanation and the code. `ayrport check` finds most of them before you upload.

### `package-refused`

The file breaks a rule of the format. The message names the rule, such as `CNT-7`, and the place, such as `cover`. `ayrport check` says it in
more words, and the [format](https://ayrport.org/format/) has each rule under its name. Often it is a member that is missing in `ayr.json`, a file that the
list names and the folder doesn't have, or a name that not every device can store.

### `package-damaged`

A file in it isn't what the contents list says of it, so a part of it changed or got lost: an `.ayr` file that was unpacked, changed and zipped by hand, or an
upload that broke. Make the file again with `ayrport pack` or your engine's add-on.

### `package-other-format`

The file follows a version of the format that this Ayrport doesn't know. Make it again with current tools. If they are newer than your Ayrport, tell its
operator.

### `package-too-large`

The file is over 256 MiB, or has more than 512 MiB or 2,000 files unpacked. Leave out source files, unused assets and debug symbols, compress large audio
and video, and put small assets together (a texture atlas, an audio sprite or your engine's data file).
Your workspace may also have a lower upload limit, which the upload is refused for at once (`upload-too-large`).

### `package-private-file`

A file has the name of something that is usually private: a key or certificate (`.pem`, `.key`, `.p12`), a file of passwords
(`.env`, `credentials.json`, `secrets.txt`), a database (`.sqlite`), a source map (`.js.map`, `.css.map`) or a folder such as
`.git` or `node_modules`. The message says which one. Everybody who can open the title can get at each of its files, so
leave it out. If it is something else that the game needs, rename it.

### `package-other-work`

You uploaded the file to one title, and its `id` is that of another. Upload it on Studio's first page: there it becomes a version of the title that
has its `id`, or a title of its own when none has. If it is a new version of this title, give the file the `id` of this one.

### `package-remix`

The title was made from somebody else's project under their terms. Its people make its versions from its draft in Studio, and no other file becomes one.

### `package-version-exists`

The title has a version with this number already, also when you deleted it since, and that one had other files. Raise `version` in `ayr.json`.

### `invalid-package`

The result of the check wasn't what it should be for this file. Upload it again; if it keeps failing, tell your Ayrport's operator.

### `processing-failed`

Ayrport couldn't finish checking the file: the check timed out or stopped. This is usually temporary, so upload
it again in a few minutes.

### `retained-quota-exceeded`

The new version would take your workspace past its storage. Remove versions you no longer need (or
delete games you no longer publish), then upload again. A source part in the file counts too.

### `title-limit`

The file would be a new title, and your workspace has as many as its plan allows. Delete one that you no longer need. If the file was meant as a new version of
a title that is there, give it that title's `id`.

### `publishing-ended`

The workspace's plan ended, or your role changed, before the upload was checked. Once you can publish in the workspace
again, upload it again.

### `upload-expired`

The upload waited too long to be checked, usually because Ayrport was busy or its processor was unavailable. Upload
it again; if it keeps happening, tell your Ayrport's operator.

### `work-retired`

The title was deleted, or a moderator hid it, while its upload waited. A deleted title gives its `id` back: upload the file again and it
becomes a new one. A hidden title takes versions again once a moderator shows it.

## Try it with the sample game

Rocket Run is a small game with saves, a leaderboard, an achievement, rooms and a preview for Explore. Download **Sample game** from Creator studio,
`rocket-run.ayr`, choose it under **Upload a file** and follow the steps above from step 4. It says that everyone may play it, so you can publish it as it is.
Its source is in [examples](../examples/README.md).
