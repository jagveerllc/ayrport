---
title: Publishing poems, graphics and music
description: "Drafts, editions and exports for poems, graphics and tracks, in Studio and over the API."
---

## Publish an edition

You need an editor's role in a workspace that [may publish](workspaces.md#publishing-rights). If the kind you want is missing,
your operator hasn't turned it on.

For a [paid edition](creator-marketplace.md), prepare a shorter music clip, a graphics set with the first image
as its free cover or a poem with an optional excerpt. Submit a new paid draft before publishing it.

1. In **Creator studio**, choose the kind under **New draft**, enter a title and a slug, and create the private draft.
2. Prepare the edition: a byline and a language, alternative text for each graphic, and playback for music. Keep the source files for
   your own records.
3. Save the edition and preview it. The first edition becomes active immediately on the draft. Later editions are inactive until
   selected.
4. Choose the audience and publish.

An assistant can [save a poem, graphics or a track from a chat](agents.md#from-a-chat-to-ayrport) in the same way, with the files you add
to its link.

Activating an edition on a published work can change what readers see immediately. For a paid work, the workspace owner
must [submit each replacement for review](creator-marketplace.md#replace-a-paid-release) in **Sales and tips** before
activation. Keep the current edition published during review so existing buyers retain access. This approval also applies
when an import or a replacement after retention is the only available edition.
When a change fails, read [Troubleshooting and verification](#troubleshooting-and-verification) before you try again.

## Free space on a graphics post

Studio holds up to 16 files so you can prepare a replacement set while an edition is live.
Keep a copy of any artwork you may want to use again. Deleting an edition is permanent.

1. Open another edition and save your edits. Check that the edition you intend to remove is inactive.
2. Choose **Delete inactive edition** for that edition and confirm. Any other edition using its files keeps them.
3. Choose **Delete unused file** and confirm for each file you want to remove. Only files that no remaining
   edition references can be deleted.

## Turn the kinds on

The person who runs the Ayrport chooses its kinds in `Catalog:EnabledKinds` ([how, and what each kind
needs](customize.md#choose-what-it-offers)). Without it they are games and stories. `settings.catalog` in
`GET /api/config` says which kinds are `readable`, `discoverable` and `publishable`. [Media](media.md) has the accepted files
and their limits.

## Publishing API

Use an authenticated publisher in the workspace. Create a draft with `POST /api/workspaces/{workspaceId}/games` and the following JSON.

```json
{"title":"Evening","slug":"evening","description":"At the water’s edge","kind":"poem"}
```

Use the returned ID to form `BASE=/api/workspaces/{workspaceId}/games/{id}`. The kind stays fixed. Read `GET BASE` before each edit and copy the current `stateToken` into the request. After uploading assets, refresh that token too.

Send one of these bodies to `POST BASE/editions`, matching the draft kind. Replace the sample IDs and tokens with the ones from your work. The response contains a `releaseId`.

**Poem**. Plain text preserves line breaks and indentation. The limit is 64 KiB of UTF-8. An optional excerpt must occur verbatim in the poem and fit within 1,000 characters. Directions are `auto`, `ltr` or `rtl`.

```json
{"stateToken":"TOKEN","author":"M","language":"en","direction":"auto","text":"A red sky\n  over water\n\nI wait.","excerpt":"A red sky","tags":["sea"]}
```

**Graphics** posts use `kind: "image"` for compatibility with existing works. One post can mix PNG, JPEG, WebP,
[static SVG and animated SVG](media.md#svg-graphics). Upload each file to `POST BASE/media` with multipart fields
`file`, `kind=illustration`, `altText` and optional `caption`. Poll `GET BASE/media/{mediaId}` until `status` is `Ready`.
Replace any `Failed` file. Put one to eight distinct ready IDs from this work into `mediaIds` in display order.
Choose the cover by its zero-based `coverIndex`. This example selects the second file. The edition freezes
captions and alternative text for the entire set.

```json
{"stateToken":"TOKEN","author":"M","language":"en","mediaIds":["e89b79b6-deb3-48d0-89c6-d168fe8a43b0","ede772c9-0ac6-4a8f-b789-65dfaff3f2e4"],"coverIndex":1,"allowDownload":true}
```

The public `/graphics` shelf uses `GET /api/works?kind=image`. Each card includes `fileCount` and an
`animated` flag for motion anywhere in that post. On `GET /api/works/{id}`, the ordered `images` array includes
each file's `mediaType`, `animated`, `previewUrl` (still WebP) and `fullUrl` (WebP or SVG). If `allowDownload`
is true, append `&download=true` to a full URL to download the processed rendition.

**Track**. Post raw WAV or MP3 bytes to `POST BASE/audio`. To prepare an excerpt, append `?clipStartSeconds=0&clipDurationSeconds=15` (whole seconds, duration 5–30). Poll `GET BASE/audio/{id}` until `Ready`. Use the returned `id` as `audioId`. Include `clipAudioId` only for the excerpt processed with that track. A single ready raster file can be included in `mediaIds` as the cover.

```json
{"stateToken":"TOKEN","author":"M","language":"en","audioId":"d9698103-48b5-4562-b587-60214d193438","lyrics":"Waves on the shore","credits":"Recording by M"}
```

All three formats require a byline and language. Optional fields include `credits`, `process`, `license`, `contentNotes`, `tags` and `accessibility`. Only general-audience works are supported in these formats.

1. Preview with `GET /api/works/{id}?preview=true&releaseId={releaseId}` as an editor. Use the returned graphic and audio URLs with the same credentials. Each read rechecks access.
2. For later editions, select one with `PUT BASE/active-release` and `{"releaseId":"RELEASE_ID","stateToken":"TOKEN"}`.
3. Save the listing with `PUT BASE` and `{"title":"Evening","description":"At the water’s edge","audience":"Public","stateToken":"TOKEN"}`. `supportUrl`, an `https` address of your own that its page links to, `labels`, [what sorts it](labels.md#label-a-title), and `color`, such as `#ffb224` for the top of its page, are optional.
4. Refresh `GET BASE`. Publish with `PUT BASE/publication` and `{"published":true,"expected":{"revision":2,"liveRevision":0,"audience":"Public","activeReleaseId":"RELEASE_ID"}}`, using the returned `metadataRevision`, `liveMetadataRevision`, `audience` and `activeReleaseId`.
5. Read the active edition at `GET /api/works/{id}`. Withdraw it with `PUT BASE/publication` and `{"published":false}`. Old public media links stop working on withdrawal.

Workspace editors can use `GET BASE/editions/{releaseId}/export` to download a JSON document containing the current listing and that edition. It works after withdrawal and when a medium is disabled, until the edition or work is removed. It includes graphic and recording IDs. Keep original media files separately.

To [free space on a graphics post](#free-space-on-a-graphics-post) over the API, use `DELETE BASE/releases/{releaseId}` to discard an inactive edition. Then `DELETE BASE/media/{mediaId}` can remove a file that no remaining edition uses.

## Troubleshooting and verification

| HTTP code | Problem | Action |
| --- | --- | --- |
| 400 | `invalid-request` | Check the field limits, asset ownership, processing status and medium. An excerpt has 5 to 30 whole seconds, and both its start and its duration. |
| 400, 415 | `invalid-audio` | Send a WAV or MP3 recording that isn't empty, with its `Content-Type`. |
| 402 | `storage-quota-exceeded` | Remove unused assets or inactive releases, or increase the workspace allowance. |
| 409 | `game-conflict` | Refresh the draft and reconcile concurrent changes before retrying. |
| 409 | `title-hidden` | A moderator hides the work. Read the decision in the account center, where you can appeal. |
| 409 | `audio-in-progress` | Wait until the track's previous recording is `Ready` or `Failed`. |
| 413 | `upload-too-large` | Send a smaller recording or edition: the workspace's `upload_bytes_mb` applies. |

With a dedicated disposable PostgreSQL database in `AYRPORT_TEST_POSTGRES`, run `dotnet test Ayrport.Tests --filter 'FullyQualifiedName~NativePublicationTests|FullyQualifiedName~AudioPublicationTests'` from `backend`. From `spa/ayrport` run `npm test -- --watch=false --include='src/app/features/studio/*studio.page.spec.ts'`. For a manual check, open a draft preview while signed out and confirm it is unavailable, then publish, withdraw and retry an old asset URL.
