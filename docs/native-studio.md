---
title: Creating in Ayrport Studio
description: "Create games, stories, poems, graphics and tracks. Save drafts, build versions and publish from Studio or through the API."
---

An operator can turn these tools off [with one setting](configuration.md#what-people-can-do-here), `Features:authoring`. Studio then
asks for a kind and a title, and takes the text you write or the files you upload.

## Create and return

The workspace shares drafts among editors. A starter becomes a private, editable draft when you confirm.
A local brief is a prompt for you to work from. Keep a copy if you need the brief later.
The inspector lets you check selected text without changing it. You can still upload a build or [connect an assistant](connect.md).

Studio supplies a fresh UUID in `Idempotency-Key` when creating a title. Retrying the same request
as the same person in that workspace returns the existing title without resetting the draft, even at
the title limit. A different request with that key returns 409. A signed-in editor can include an
`initialDraft` object with that key for a text-only story or poem. With projects enabled, a game can
start with a buildable `game/project.v1` object for `lantern-v1` or `ember-v1` without attachments.
The server checks storage and title limits together. A failed creation leaves neither the title nor a
working draft. API keys and connected assistants cannot supply `initialDraft`. A separate external
assistant save creates a version and cannot replace the shared working draft.

## Design a game

Where the operator has [enabled projects](configuration.md#game-projects), choose **Build in Studio**
and pick a kit. **Create draft** saves the project immediately, so reopening **Design** after a
playtest brings back the chosen kit even without edits. You can still upload a ZIP.

In Lantern Run, try moving a pressure plate, drawing a platform route and linking the plate to a
gate. Check the route to the exit before building. Rooms need a spawn and an exit and must fit the
kit’s limits.

Choose Ember Pass to make a 3D downhill game. Ride through the gates and brake to line up
the next turn. Edit the path, place checkpoints, and adjust grip, steering and the camera.
Each gate must be reachable from the previous one. Try both routes at a fork. Keep stable
course IDs when updating a game so returning players can resume. Try low detail on slower devices.
Where game suggestions are available, review a proposed starter or a change to a selected setting
before applying it. You can edit either game without a provider.

- Use practice to test an edit, a selected point or the timed room. This runs on a dedicated
  game host. Nothing is uploaded by practice, and the practice session has no connected saves,
  scores or achievements. Your shared draft can still autosave while you edit.
- **Export private source** keeps the editable project. It can include unfinished rooms. Store
  it safely. A kit-only project exports as JSON. With attachments, the private ZIP contains
  the project and its files, checked by SHA-256 on import. Attachments stay out of gameplay.
  A private ZIP is limited to 256 MiB, 1,000 attached files and 32 MiB per file.
  Importing source lets you edit it again. An external playable ZIP cannot recover source.
- **Export playable ZIP** builds a runnable game. Players can inspect its code and all its
  gameplay data, including level names and hints. Keep secrets out. The ZIP omits draft history,
  private discussions, assistant requests, credentials and player records.
- Save a version when ready. Processing runs just as for an uploaded game. A successful native
  build keeps its private source with the version for workspace editors. Download it before
  removing a version. A connected preview can read or write actual player progress.
- A free build includes a challenge from the selected room. Check its objective and timer,
  then [stage, preview and enable it](gamelets.md#publish) separately. Saving a project or
  finishing practice never enables a gamelet or publishes a title.
- Selling a game? Keep a second level in the full title. Win the selected challenge in practice,
  then approve the entire selected level, including its name and hints, for the public demo.
  A standalone build packages that level with its runtime and license in its own folder.
  Check the demo again after an edit. You can also sell a full game with no gamelet.

## Design artwork

With [private media](configuration.md#private-media) enabled, choose **Create artwork or use library**
when adding graphics, a track cover, a scene picture or a listing image. Start with a blank canvas,
the Afterglow landscape or the animated Transit design. Select a layer by name to edit its position,
size, rotation, mask and color. Drag on the canvas or use the numerical controls. Scrub through a
loop before exporting. Review PNG uses the current frame. Use the supported vector shapes for motion.
An unsupported effect needs a still export or a change to the design.

**Keep the layers.** Download a project for an offline copy or use Library to save it for workspace
editors. Files can contain embedded originals, including pixels outside the crop. Record permissions
and required attribution. Only include images you can share with this workspace. Earlier versions
remain available. Open an older version and save a copy to branch from it. Opening the latest
version lets you add another revision. Replacing one placement leaves other titles unchanged.
The library lists saved projects and placed title images that block deletion. Each scene
picture placed from the library also keeps its source versions in the private story draft.
To release those references, replace or remove the picture and save the draft. Published
stories and samples contain the rendered picture without its private library IDs.

To update one picture
in a set, select that picture at the review step. The old version stays unchanged. Remove unused
pictures from the title when no saved version still needs them. The rendered copies already placed
in titles have their own retention and access rules.

**Check the result.** Review the rendered artwork, describe it for people who cannot see it and
check the required credit. Keep necessary credits with the title when a destination has no caption.
Use a still for a track cover or logo. Graphic sets contain up to eight files. Reorder the set,
check the cover and download permission, and wait for processing before saving a version. The
cover of a paid set stays public. For a story, review the picture in the scene and any excerpt
that uses it. A logo or gallery upload can affect a published page as soon as processing finishes.
Review the listing form before uploading. The editor's export alone never publishes a file.

**Optional suggestions.** Selected boxes can be sent for a layout or palette proposal.
The provider sees the brief, positions, sizes and colors. Review the proposed values before applying.
Image generation is a separate opt-in. A masked edit transfers the entire flattened frame and mask.
Check both previews, the provider terms and your rights before sending. Return to the same title
to review, use or reject the result. Accepted pictures become new layers. Save the project to keep
them. Generation can consume operator funds even if you later cancel or discard the result.

## Open a story with a custom reader

Studio builds stories with the standard reader. If you see a warning when opening an uploaded
version, choose whether to work on a copy. Check the pictures, sounds and navigation in the
new version before publishing. The saved original stays available. To keep custom reader code
or styling, edit the original project separately and upload a complete ZIP. A paid story also
needs [separate, approved samples](creator-marketplace.md#make-a-free-excerpt-in-the-story-editor).

## Request a writing suggestion

Where the operator has enabled the [writing pilot](configuration.md#optional-studio-suggestions),
open the inspector on a poem or story. Save your current shared draft. Pick a stanza
or a scene, describe the change, then review the provider notice and text to send.
A request can propose a fresh poem, line breaks, a rewrite, feedback, a verbatim
excerpt or a short branching outline. Unchecked previous replies stay out of follow-up requests.

Compare before applying. The reply itself is private to this session. Applying it saves a
change to the shared draft. Undo is available for the last accepted change while its content
is still current. If another editor saves, reopen the latest draft and make a fresh request.
If the provider is unavailable or you run out of requests, you can still write, preview and publish.
When a rewrite changes narrated text, play the recording and check the paragraph times and
alternatives in the scene editor. Confirm the matches before saving a version. If the new
paragraphs no longer fit the cues, adjust the rewrite or update the scene manually.
Check any excerpt after revising its source and review each selected scene and its complete
media files before making a free preview of a paid story.

## Compose or record

Open a track and choose **Compose or record**. Set a tempo, choose an instrument and tap
steps to write notes. Each bar has sixteen steps. Select a few bars, listen on a loop and
arrange sections. Locked bars stay out of suggestions. Only accepted additions enter the
score. Undo an edit to remove it.

Import recordings or choose **Record** to open a separate recording window. Use HTTPS,
allow the window to open and grant microphone access there. Stop and review before sending
the take to the editor. Canceling discards it. If permission is unavailable, import a file.
Use time fields to trim, split, pan and fade clips. Listen to a part on its own before mixing.

Save your editable project to Library or download a copy. The project includes the pinned
instrument bank version, notes, mix, source recordings, credits and private provenance.
Keep it private. Library projects reference imported library recordings by version. Two identical
recordings can have different licenses, so the project keeps each version separately. The project
and each source must fit separately in 32 MiB. Other takes are embedded, so add large originals
through Library first. A portable download includes the audio and can be up to 130 MiB.

Use **Review mix** for PCM WAV or **Review MP3** for a smaller file. The recording can be
0.1 to 900 seconds and must fit both the workspace limit and 96 MiB. The separate MP3 worker
uses [LAME](https://lame.sourceforge.net/) through
[@breezystack/lamejs 1.2.7](https://github.com/shijinyu/lamejs), licensed under LGPL-3.0.
To replace or rebuild the encoder, update the dependency and rebuild the SPA.
Confirm rights before placing a master. Review attribution in the title details. A verified
replacement clears the previous sample. Cut a new 5–30 second sample for a paid track.

In a story, record or import a take for each paragraph. Review the transcript, captions
and timing, then mix the scene. Revisit changed text before exporting. Effects are lowered
under speech. Listen to every branch and check the sample separately. Only packaged files
are needed for playback.

A configured provider can propose an original non-vocal clip or read one approved paragraph.
Review the exact material and permission before sending. Listen to pronunciation and pace,
then accept or reject the result. If you edit the text while waiting, you can still cancel the
job or discard the recording. Use a voice result only with the paragraph it matches.
The recording is a single clip. Always keep your own rights
records and include required disclosures in the listing. Cloning and impersonation are excluded.

## Make your own

Open **Explore → Make your own**. A bundled starter carries its own license. Community
starters require the source owner’s permission for the specific version you see. Read the
component list, credit and terms before accepting. Choose a workspace where you can create
titles. You get one independent, unpublished draft there. The author’s private work, sales
and player activity stay behind. A retry opens the same draft.

**Invite a remix.** In Studio, a workspace owner can review the exact editable material
under **Community remixes** in Details. Check names and hints for anything private. Use
a public credit you have permission to share. Confirm rights for every included component.
The current pilot supports the text of a poem and verified, self-contained free Lantern
and Ember projects. An uploaded game ZIP cannot become a starter. A new release requires
new approval. Withdraw an existing offer before replacing it.

**Use a community starter.** Adapt it in the chosen workspace and publish it for free here.
The required credit stays with it across versions. Keep any additional contributor credits
in the listing. You can’t sell the copy, request tips, add a separate license, invite another
remix, redistribute it elsewhere or send it to an AI tool. This includes manual copying.
Buying, downloading or previewing a title gives no permission to remix it.

**Withdraw or report.** Withdrawal stops new copies. A copy made with permission keeps its
credit and terms. Report a disputed source or copy from its title page. Use Support to
provide rights evidence or appeal an individual decision.

## Publish a work

You need an editor's role in a workspace that [may publish](workspaces.md#publishing-rights). If the kind you want is missing,
your operator hasn't turned it on.

1. In **Creator studio**, choose an enabled kind. Start blank, describe your idea, or import your work. For a poem or story you can preview a starter before creating a title. Give it a name and create your private draft.
2. Write the poem, add the graphics, or choose the recording. Files upload as soon as you choose them, and then ask for what they still need: a
   description for each graphic, and for a track with a price a free sample. Keep the source files for your own records.
3. Under **Details**, check the byline and the language, and choose who can open it. Where titles can be sold, choose **Free**, or **Paid** with
   [a price](creator-marketplace.md).
4. Choose **Publish**. It saves everything on the page and puts it online. Or choose **Save version** first, and then **Open private preview**.

The page is the same for every kind of title: its state and what is left to do on top, then a tab for the work, one for its details and one for its
[statistics](publishing.md#7-publish). The save bar at the bottom shows what remains to be saved.

What you write saves itself in the workspace as a draft while you work, for a poem, graphics, a track and a story. You can go on in another browser, and so
can the other editors. Choose **Save version** to make a version of it. This leaves pending listing edits alone. Choose **Update live listing** separately to change published details. **Discard the draft** goes back to the newest version.

- **Details**, such as the title, the byline and the tags, belong to the title. On a published one they are live as soon as you save them.
- **The work itself** is kept in versions. Saving makes a new one, and people keep the version you published until you choose **Publish this
  version**, or **Save and publish** right away. **Open in the editor** starts from an earlier version.

**The sample of a track** is a part of its recording, 5 to 30 seconds long. Listen to the recording in the editor, choose **Start it where the recording plays
now**, then **Cut the sample**. You can cut another one at any time without sending the recording again.

An assistant can [save a poem, graphics or a track from a chat](agents.md#from-a-chat-to-ayrport) in the same way, with the files you add
to its link.

People who bought a paid work get a new version [after its review](creator-marketplace.md#publish-a-new-version-of-a-paid-title).
When a change fails, read [Troubleshooting and verification](#troubleshooting-and-verification) before you try again.

## Free space on a graphics post

Studio holds up to 16 files so you can prepare a replacement set while a version is live.
Keep a copy of any artwork you may want to use again. Deleting a version is permanent.

1. Under **Versions**, choose **Delete** for one you don't need and confirm. Any other version that uses its files keeps them.
2. Under **Files that this version doesn't use**, choose **Delete** for each file you want to remove and confirm. A file that a remaining
   version uses can't be deleted.

## Turn the kinds on

The person who runs the Ayrport chooses its kinds in `Catalog:EnabledKinds` ([how, and what each kind
needs](customize.md#choose-what-it-offers)). Without it they are games and stories. `settings.catalog` in
`GET /api/config` says which kinds are `readable`, `discoverable` and `publishable`. [Media](media.md) has the accepted files
and their limits.

## Publishing API

The API calls a version a *release*, and what a version of a poem, graphics or a track holds its *edition*.

Use an authenticated publisher in the workspace. Create a draft with `POST /api/workspaces/{workspaceId}/games` and the following JSON.

```json
{"title":"Evening","slug":"evening","description":"At the water’s edge","kind":"poem","work":{"author":"M","language":"en","credits":"To N"},"tags":["sea"]}
```

`work` says [who made it and how](contracts.md#game-page-details). Without it, the byline is the workspace's name and the language English. Only
general-audience works are supported in these formats, and `contentNotes` can say what to know before opening one.

Use the returned ID to form `BASE=/api/workspaces/{workspaceId}/games/{id}`. The kind stays fixed.

Send one of these bodies to `POST BASE/editions`, matching the draft kind. Replace the sample IDs with the ones from your work. The response
contains a `releaseId`. On a draft that was never published, the newest version is the active one.

**Poem**. Plain text preserves line breaks and indentation. The limit is 64 KiB of UTF-8. An optional excerpt must occur verbatim in the poem and fit within 1,000 characters. Directions are `auto`, `ltr` or `rtl`.

```json
{"direction":"auto","text":"A red sky\n  over water\n\nI wait.","excerpt":"A red sky"}
```

**Graphics** posts use `kind: "image"` for compatibility with existing works. One post can mix PNG, JPEG, WebP,
[static SVG and animated SVG](media.md#svg-graphics). Upload each file to `POST BASE/media` with multipart fields
`file`, `kind=illustration`, `altText` and optional `caption`. Poll `GET BASE/media/{mediaId}` until `status` is `Ready`.
Replace any `Failed` file. Put one to eight distinct ready IDs from this work into `mediaIds` in display order.
Choose the cover by its zero-based `coverIndex`. This example selects the second file. The edition freezes
captions and alternative text for the entire set.

```json
{"mediaIds":["e89b79b6-deb3-48d0-89c6-d168fe8a43b0","ede772c9-0ac6-4a8f-b789-65dfaff3f2e4"],"coverIndex":1,"allowDownload":true}
```

The public `/graphics` shelf uses `GET /api/works?kind=image`. Each card includes `fileCount` and an
`animated` flag for motion anywhere in that post. On `GET /api/works/{id}`, the ordered `images` array includes
each file's `mediaType`, `animated`, `previewUrl` (still WebP) and `fullUrl` (WebP or SVG). If `allowDownload`
is true, append `&download=true` to a full URL to download the processed rendition.

**Track**. Post raw WAV or MP3 bytes to `POST BASE/audio`. To cut a free sample, append `?clipStartSeconds=0&clipDurationSeconds=15` (whole seconds, duration 5–30). Poll `GET BASE/audio/{id}` until `Ready`. Use the returned `id` as `audioId`. Include `clipAudioId` only for the sample cut from that track. `POST BASE/audio/{id}/clips` with `{"startSeconds":45,"durationSeconds":20}` cuts another sample from a recording that is ready. A single ready raster file can be included in `mediaIds` as the cover.

```json
{"audioId":"d9698103-48b5-4562-b587-60214d193438","lyrics":"Waves on the shore"}
```

1. Preview with `GET /api/works/{id}?preview=true&releaseId={releaseId}` as an editor. Use the returned graphic and audio URLs with the same credentials. Each read rechecks access.
2. Put a later version of a published title live with `PUT BASE/active-release` and `{"releaseId":"RELEASE_ID"}`. Send the `stateToken` of `GET BASE` too, to be refused when somebody changed the title since.
3. Save the listing with `PUT BASE` and `{"title":"Evening","description":"At the water’s edge","audience":"Public","stateToken":"TOKEN"}`, with the current `stateToken` of `GET BASE`. `work` and `tags`, as when you made it, `contentNotes` together with `"suitability":"general"`, `supportUrl`, an `https` address of your own that its page links to, `labels`, [what sorts it](labels.md#label-a-title), and `color`, such as `#ffb224` for the top of its page, are optional.
4. Refresh `GET BASE`. Publish with `PUT BASE/publication` and `{"published":true,"expected":{"revision":2,"liveRevision":0,"audience":"Public","activeReleaseId":"RELEASE_ID"}}`, using the returned `metadataRevision`, `liveMetadataRevision`, `audience` and `activeReleaseId`.
5. Read the active edition at `GET /api/works/{id}`. Withdraw it with `PUT BASE/publication` and `{"published":false}`. Old public media links stop working on withdrawal.

Workspace editors can use `GET BASE/editions/{releaseId}/export` to download a JSON document containing the title's current details and that edition. It works after withdrawal and when a medium is disabled, until the edition or work is removed. It includes graphic and recording IDs. Keep original media files separately.

To [free space on a graphics post](#free-space-on-a-graphics-post) over the API, use `DELETE BASE/releases/{releaseId}` to discard an inactive edition. Then `DELETE BASE/media/{mediaId}` can remove a file that no remaining edition uses.

## Troubleshooting and verification

| HTTP code | Problem | Action |
| --- | --- | --- |
| 400 | `invalid-request` | Check the field limits, asset ownership, processing status and medium. A sample has 5 to 30 whole seconds, and both its start and its duration. |
| 400, 415 | `invalid-audio` | Send a WAV or MP3 recording that isn't empty, with its `Content-Type`. |
| 402 | `storage-quota-exceeded` | Remove unused assets or inactive releases, or increase the workspace allowance. |
| 409 | `game-conflict` | Refresh the draft and reconcile concurrent changes before retrying. |
| 409 | `title-hidden` | A moderator hides the work. Read the decision in the account center, where you can appeal. |
| 409 | `draft-conflict` | Somebody else changed the [draft](contracts.md#drafts) since you read it. Read it again, then save with its new `revision`. |
| 409 | `draft-files-missing` | Send the files that the draft names to `PUT BASE/draft/files/{sha256}` first, or name them all when the version it started from was deleted. |
| 409 | `audio-in-progress` | Wait until the track's previous recording is `Ready` or `Failed`. |
| 413 | `upload-too-large` | Send a smaller recording or edition: the workspace's `upload_bytes_mb` applies. |

With a dedicated disposable PostgreSQL database in `AYRPORT_TEST_POSTGRES`, run `dotnet test Ayrport.Tests --filter 'FullyQualifiedName~NativePublicationTests|FullyQualifiedName~AudioPublicationTests'` from `backend`. From `spa/ayrport` run `npm test -- --watch=false --include='src/app/features/studio/*.spec.ts'`. For a manual check, open a draft preview while signed out and confirm it is unavailable, then publish, withdraw and retry an old asset URL.
