---
title: Graphics and audio
description: "Upload, processing, review and delivery for graphics, logos, galleries, tracks and clips."
---

[Publish a graphic](native-studio.md#publishing-api) with one to eight files. Combine still pictures,
scalable artwork and animated SVGs in one post. Each file has its own alternative text and optional caption.
See [SVG graphics](#svg-graphics) for an example.

Publishers give each game a logo and up to 8 gallery images (illustrations or gameplay screenshots). The catalog,
game cards and the game's page show them. These files are uploaded through the API, checked,
converted to WebP by the isolated processor, and served through the API with the game's own access rules. Nothing is
bundled with the SPA.

For a game, choose a still PNG, JPEG or WebP of up to 16 MiB, or for the gallery a [drawing](#svg-graphics), say in the alternative text
what it shows, and wait until it is processed. On a published game, players [see the change](#live-images) as soon as it is ready. When an image is refused,
[Problems](#problems) says why. For music, go to [Tracks and clips](#tracks-and-clips).

- [SVG graphics](#svg-graphics)
- [Limits](#limits)
- [Renditions](#renditions)
- [Processing and isolation](#processing-and-isolation)
- [Live images](#live-images)
- [Who can see media](#who-can-see-media)
- [API](#api)
- [Problems](#problems)
- [Seeding media for existing games](#seeding-media-for-existing-games)
- [Tracks and clips](#tracks-and-clips)

The picture that somebody uploads for a [collection](catalog.md#curate-a-collection) takes the same path, with the limits of an
illustration. It counts toward no workspace, because a collection belongs to a person.

## SVG graphics

Graphics (the `image` publication kind) and the galleries of games and stories accept SVG. Logos and
track covers use the [raster formats](#limits). The API recognizes files by their bytes. On the page of a game or
story, a moving drawing stands still as the cover, and moves in the gallery only while it is open.

```xml
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 80">
  <title>Rising moon</title>
  <rect width="120" height="80" fill="#13284a"/>
  <circle cx="60" cy="45" r="16" fill="#ffe7b3">
    <animate attributeName="cy" values="45;25;45" dur="12s" repeatCount="indefinite"/>
  </circle>
</svg>
```

- Save UTF-8 XML with the default SVG namespace. The input and normalized drawing must each fit
  `limits.maxSvgBytes` (512 KiB). Set a `viewBox` or positive integer pixel dimensions. The viewport
  may be as small as 1 × 1 and must fit the same side and pixel caps as raster files.
- Use basic shapes (`path`, `line`, `rect`, `circle`, `ellipse`, `polygon`, `polyline`), groups, titles,
  descriptions and presentation attributes. Use named colours, hex colours or local `url(#id)`
  paints pointing to linear or radial gradients in `defs`. Transforms support translate, rotate and scale.
- Use up to 256 `animate` and `animateTransform` elements inside shapes or groups. Supported
  `attributeName` values are `opacity`, `fill-opacity`, `stroke-opacity`, `fill`, `stroke`, `cx`, `cy`,
  `x`, `y`, `r`, `rx`, `ry` and, for `animateTransform`, `transform`. Supply `from` and `to` or 2–64
  semicolon-separated `values`. Set `dur` from 50 ms to 3,600 seconds using `ms` or `s`. Use clock
  offsets for `begin` and a positive count or `indefinite` for `repeatCount`. Timing may be linear or discrete.
- Stay within 4,096 elements, 32 levels of nesting, 32 attributes per element and 256 gradient stops.
  Paths and point lists allow up to 8,192 numbers each and 65,536 in total. Convert text to outlines.
  Scripts, event handlers, CSS, linked or embedded resources, reusable references, filters, foreign
  namespaces, document types and processing instructions are rejected.

The API constructs a clean drawing from supported elements and attributes. The isolated processor repeats
the check and draws the base geometry as still WebP posters. The preview fits 960 × 960 and the thumbnail
is a centred 480 × 270 crop. The full rendition is a normalized SVG that retains motion. The trusted worker
parses that file again, checks its dimensions and animation type and requires byte-for-byte canonical output.
Use matching API and processor versions for the `svg` processing profile.

The API verifies the stored SVG's digest on each GET and serves it as `image/svg+xml` with `nosniff` and
a sandboxed content security policy. Display it through an `<img>` element. Use the preview URL for still
covers or reduced motion. Reads of [published graphics](native-studio.md#publishing-api) require an active
edition, follow its audience and count toward workspace delivery. Studio uploads stay private until selected
in a published edition.

## Limits

These limits apply to raster files on graphics posts and to game media.

| What | Limit |
|---|---|
| File | One per upload, at most 16 MiB. PNG, JPEG or WebP, recognized by its bytes; the declared type is ignored. GIF, BMP, TIFF, HEIC, AVIF, HTML and anything else are refused |
| Structure | One complete still image: a PNG read to `IEND`, a JPEG to its end marker, a WebP to its RIFF length. What a phone puts after a JPEG's end (a second picture for bright screens, its own data) is left out; data after a PNG or WebP, another file format inside its metadata (archives, PDF, markup, script), truncation and animation (APNG, animated WebP) are refused |
| Dimensions | Read from the header before anything is decoded: at most 8192 pixels on a side and 25,000,000 pixels in all. A logo at least 128 × 128; a gallery image at least 320 pixels on its long side and 180 on its short side |
| Count | One logo; a new one replaces the old when it is ready, and only one logo upload may be processing. At most 8 gallery images, counting those still processing; refused ones don't count |
| Alt text | Required: 1 to 250 characters after trimming, no control characters or bidirectional overrides |
| Caption | Optional: at most 200 characters, same rules. A logo has none |
| Rate | 20 uploads a minute per person |
| Storage | The renditions count toward the workspace's `retained_bytes_mb` with its release files ([limits](workspaces.md#limits)); an image that doesn't fit fails with `retained-quota-exceeded` |

These are constants, not configuration (`GameMediaLimits`). `GET .../media` returns them as `limits`.

## Renditions

Every raster rendition is WebP, re-encoded from the decoded pixels, so no byte of the upload is ever served. EXIF orientation
is applied, colours are converted to sRGB, and the output carries no EXIF, XMP, ICC profile or any other metadata.

| Kind | Rendition | Size |
|---|---|---|
| Logo | `full` | Centre-cropped square, 512 × 512 (smaller when the image is) |
| Gallery | `full` | Fits 1920 × 1920, aspect kept, never enlarged |
| Gallery | `preview` | Fits 960 × 960 |
| Gallery | `thumb` | Centre-cropped to 16:9, at most 480 × 270 |

## Processing and isolation

Raster codecs are native code, and a crafted image can exploit them: header limits stop decompression bombs but not a
codec bug (libwebp's CVE-2023-4863 was exploited through WebP files). So decoding happens only in the isolated
processor that already checks game packages, never in the API:

1. The API reads the upload's header in managed code, without decoding a pixel, and applies every limit above. It
   stores the source and answers `202` with the image `Pending`.
2. The processor repeats the header check, requires the codec's own reading of the header to agree, decodes with the
   pixel cap, and writes the renditions and an inventory, or a rejection with its reason. In Development it is a child
   process with an empty environment (`Ayrport.Processor --media`); with `Processing:Mode=job` it is one Kubernetes
   Job per image (`--media-remote`) with signed URLs for that image's source and output only, no token or identity, a
   read-only root and HTTPS egress only.
3. The trusted worker never decodes. It checks the output in managed code: exactly the expected renditions, each at
   most 4 MiB, their SHA-256 digests, a WebP container holding image and alpha chunks only, and dimensions that match
   the source. Then it stores the renditions and makes the image `Ready`, or records why it was refused (`Failed`).

Media uploads therefore work exactly where game uploads do: in Development with local storage and local processing,
or with `Storage:Mode=gcs` and `Processing:Mode=job`. Otherwise uploads answer `503` `media-unavailable`, and games
have no media.

Storage uses the existing settings; there are no new keys. Locally, sources, processor output and renditions are under
`Storage:Root` (`media-sources/`, `media-staging/`, `media/`). On GCS, sources and outputs are in
`Storage:UploadBucket` under `media/<id>/`, and renditions in `Storage:ReleaseBucket` as `media/<id>/<rendition>.webp`
or `media/<id>/full.svg`. Both buckets stay private. A media Job is named `ayrport-media-<id>` (a package's, `ayrport-<id>`); the worker
deletes either as soon as its result is recorded, and Kubernetes deletes one it missed 5 minutes after it finished. Until
then it counts toward the chart's `processor.quota.activeJobs`, finished or not.

## Live images

A published game shows an image as soon as it is ready. While a new logo is processing,
the old one stays visible. A failed upload leaves the listing untouched.

Editing a ready image's alt text, caption or type, reordering ready images, or deleting
one changes the [live listing](contracts.md#live-details) and its metadata revision in the
same transaction. Removing an image hides it immediately. A cleanup worker deletes its
files and then its database rows. Previously cached public images can remain visible
until their cache entry expires.

## Who can see media

| Route | Access |
|---|---|
| Player: `/api/games/{gameId}/media/{mediaId}/{rendition}` | Exactly as `GET /api/games/{gameId}`, with the same optional `?preview=true`: the audience (private, people, team, unlisted, public), publication, whether a moderator hides the game, the publisher's paid-through boundary and the delivery allowance |
| Graphic at `/api/works/{gameId}/images/{mediaId}/{rendition}` | Requires access to this edition. Only its selected files can be read. Before a [purchase](workspaces.md#paid-titles), a set with its first graphic selected as cover shares that graphic. Older single-image listings and sets with a different cover share only its `preview` and `thumb`. |
| Cover of a [collection](catalog.md#curate-a-collection) at `/api/collections/{id}/cover/{pictureId}/{rendition}` | Whoever can open the collection. Only the picture that is its cover now |
| Studio: `/api/workspaces/{workspaceId}/games/{gameId}/media/{mediaId}/{rendition}` | Owners, Admins and Members of the game's workspace, also after its publishing right has lapsed; nobody while a moderator hides the game |

A private game's media is never served anonymously. Each route answers `HEAD` exactly as `GET`, after the same access
check and with the same headers and the rendition's `Content-Length`, but without its bytes. Each rendition has a content type of
`image/webp` or `image/svg+xml` with `X-Content-Type-Options: nosniff` and a strong `ETag` (the rendition's SHA-256, so
`If-None-Match` answers `304` after the access check).

The player route allows shared caching only for public titles without a content notice, also when the title has to be bought:
its pictures are there to show what it is. The cover of a public collection may be cached too. Both send `Cache-Control: public, max-age=300`. The cache lifetime ends at the publisher's paid-through boundary
if that comes sooner. A takedown can leave a cached image visible for up to five minutes.

Other images, including previews and artwork for unlisted titles, use `private, no-store` with
`Cross-Origin-Resource-Policy: same-origin`. Anyone with an unlisted game's link can still see its
artwork. Game media bytes are exempt from game delivery. Graphics posts are
metered as native works.

The SPA shows public images with a plain `<img>`. For other images it uses `HttpClient` to include
credentials when available and displays the result from a blob URL.

## API

`…` is `/api/workspaces/{workspaceId}/games/{gameId}`. JSON is camelCase.

Editors can use a [personal API key](contracts.md#api-keys) with Read to list images, poll
processing and fetch Studio renditions. Uploading, editing, reordering and deleting require Write,
plus Publish if the game is published.

While a moderator hides the game, editors can list its images but cannot upload, edit, reorder
or delete them. A replacement still processing at that moment cannot displace the current logo.

| Route | Who | Request and response |
|---|---|---|
| `GET …/media` | Owner, Admin, Member | `{ items: StudioMedia[], limits }`, logo first, then the gallery in order |
| `POST …/media` | Publishing right; the game isn't hidden | `multipart/form-data`: `file`, `kind` (`logo`, `illustration`, `screenshot`), `altText`, `caption`. `202` with the `Pending` image |
| `GET …/media/{mediaId}` | Owner, Admin, Member | One image; poll it until `Ready` or `Failed` |
| `PATCH …/media/{mediaId}` | Publishing right | `{ altText, caption, kind? }`; `kind` only between `illustration` and `screenshot`, and a logo has no caption |
| `PUT …/media/order` | Publishing right | `{ mediaIds }`, every gallery image exactly once. Answers like `GET …/media` |
| `DELETE …/media/{mediaId}` | Owner, Admin, Member | `204` |
| `GET /api/games`, `GET /api/games/{gameId}` | As before | Gain `media: { logo, gallery }` with ready images only; the catalog's gallery is just the cover |

```ts
interface StudioMedia {
  id: string; kind: 'logo' | 'illustration' | 'screenshot'; position: number;
  altText: string; caption: string | null; createdAt: string;
  status: 'Pending' | 'Processing' | 'Ready' | 'Failed';
  errorCode: string | null;        // why it was refused: a code from Problems, or processing-failed
  image: MediaImage | null;        // when Ready (and the game isn't hidden)
}
interface MediaImage {
  id: string; kind: 'logo' | 'illustration' | 'screenshot'; altText: string; caption: string | null;
  public: boolean;                 // the URLs need no credentials
  renditions: { full: Rendition; preview?: Rendition; thumb?: Rendition };
}
interface Rendition {
  url: string; width: number; height: number;
  mediaType: 'image/webp' | 'image/svg+xml'; animated: boolean;
}
```

## Problems

Besides the access problems in [workspaces.md](workspaces.md#problems) (`402` `publishing-plan-required`, `403`
`publisher-role-required`, `404` `not-found`):

| Status | `code` | When |
|---|---|---|
| 400 | `invalid-request` | Missing or invalid alt text, caption or kind; no file, or not a multipart form; an order that doesn't name every gallery image exactly once |
| 403 | `cross-site-request` | A browser sent the upload from another site, or from an origin on this site that isn't the app's (a game's) |
| 409 | `media-limit-reached` | The game gallery has 8 files or the graphic already has 16 uploads |
| 409 | `media-upload-pending` | A logo upload is still processing |
| 409 | `title-hidden` | Changing images on a game that a moderator hides |
| 409 | `game-conflict` | The game or the image changed concurrently; reload |
| 413 | `image-too-large` | Over 16 MiB for raster files or 512 KiB for SVG |
| 415 | `unsupported-image` | Unsupported file type for this publication |
| 422 | `invalid-image` | Truncated or animated raster, extra data, or malformed or unsupported SVG |
| 422 | `image-dimensions` | Outside the dimension limits |
| 503 | `media-unavailable` | Storage or processing is off, or the stored file can't be read |

The same codes (or `processing-failed`) appear as `errorCode` on an image the processor refused, and
`retained-quota-exceeded` on one whose renditions didn't fit under the workspace's `retained_bytes_mb`.

## Seeding media for existing games

To add artwork to a game for the first time, set `AYRPORT_API_KEY` in your secret store and
`GAME_ID` to the ID shown in Studio. Replace the example origin. Check the existing images
first because a new logo replaces the previous one and repeating an upload adds a gallery entry.

```sh
API=https://ayrport.example.org
ayrport_request() {
  printf 'Authorization: Bearer %s\n' "$AYRPORT_API_KEY" | curl -fsS -H @- "$@"
}
WORKSPACE_ID=$(ayrport_request "$API/api/api-keys/current" | jq -er '.workspaceId | @uri')
GAME="$API/api/workspaces/${WORKSPACE_ID:?}/games/${GAME_ID:?}"
ayrport_request "$GAME/media" | jq '.items'

# The logo, then each gallery image in order.
ayrport_request -F file=@logo.png -F kind=logo -F 'altText=A small rocket circling a moon' "$GAME/media"
ayrport_request -F file=@cover.webp -F kind=illustration \
  -F 'altText=A rocket lifting off a moon base at dawn' -F 'caption=Lift off.' "$GAME/media"
ayrport_request -F file=@level-1.png -F kind=screenshot \
  -F 'altText=The ship dodging asteroids in the first level' -F 'caption=Mind the rocks.' "$GAME/media"

# Each answers 202 with "status": "Pending". Wait until none is Pending or Processing.
ayrport_request "$GAME/media" | jq '.items[] | {id, kind, status, errorCode}'

# Optional: put the gallery in a different order (every gallery id, once).
ayrport_request -X PUT -H 'Content-Type: application/json' \
  -d '{"mediaIds":["<id>","<id>"]}' "$GAME/media/order"
```

Uploads are limited to 20 a minute per person. The workspace needs a publishing right.
Ready images appear on a published game immediately. Uploading an image never publishes a draft.

## Tracks and clips

An instance with `track` in `Catalog:EnabledKinds` can accept raw MP3 (`audio/mpeg`) or PCM WAV
(`audio/wav`). A track must be at least 100 milliseconds long and at most 15 minutes. The smaller of
96 MiB and the workspace's `upload_bytes_mb` applies. Check the ingress body limit when enabling uploads.

1. As an editor, send the recording as the request body to
   `POST /api/workspaces/{workspaceId}/games/{gameId}/audio`. To select a clip at the same time,
   append `?clipStartSeconds=20&clipDurationSeconds=10`. Both values must be whole seconds. Start at zero
   or later and choose 5 to 30 seconds that fit entirely inside the recording.
2. Keep the `id` and optional `clipAudioId` from the 202 response. Poll `GET` on the same path with
   `/{id}` appended until `status` changes from `Pending` or `Processing` to `Ready` or `Failed`.
   Malformed audio, an excerpt beyond the end of the song or insufficient retained storage can cause failure.
3. On success, save an edition with `audioId` set to the recording ID. Include `clipAudioId` to make the clip
   part of that edition. The clip must belong to the recording. Check the recording and clip in preview
   before approval.
4. To choose another part later, send `POST` with `/{id}/clips` appended to that path and
   `{"startSeconds":45,"durationSeconds":20}`. The 201 response has the new `clipAudioId`, ready to use in an edition.
   The recording isn't needed again.

Editors can play either with `GET` and `/{id}/stream` appended, also before an edition has it.

The isolated processor converts samples to 44.1 kHz stereo, measures 128 waveform peaks and encodes the
track and any clip of the upload separately at 128 kb/s MP3. A clip that is cut later is a copy of the stored stream's
frames, so it needs no processing. The processor discards source metadata and embedded artwork.
All stored streams count toward `retained_bytes_mb`. The worker removes source files after processing.
Unattached recordings and clips are eligible for cleanup after 24 hours. A validated edition keeps the recording
and its clip even if another edition is active.

Use the edition's `audioUrl` and optional `clipUrl` for playback. Each `GET` or `HEAD` checks the exact
work, release and audience again. A clip has the same access rules as its recording. Responses use
`private, no-store`. A single HTTP byte range returns 206. Invalid, multiple or unsatisfiable ranges
return 416. Bytes count as downloaded in blocks of up to 256 KiB before they are sent, so stopping mid-block can
still count that block. HEAD requests and rejected ranges count nothing.

| HTTP status | Code | Action |
|---|---|---|
| 400 or 415 | `invalid-audio` | Send a nonempty MP3 or PCM WAV with its correct media type. |
| 400 | `invalid-request` | Check both clip parameters or remove both. The clip has to end before the recording does. |
| 402 | `storage-quota-exceeded` | Remove unused assets or inactive releases, or increase the workspace allowance. |
| 409 | `audio-in-progress` | Wait for the previous upload of this work to finish. |
| 413 | `upload-too-large` | Reduce the source file size. |
| 429 | `download-limit` | The publisher's titles reached their limit of monthly downloads. It ends on the 1st. |
| 429 | `visitor-download-limit` | This visitor downloaded their share of that limit. It refills over a day. |

FFmpeg with the libmp3lame encoder is in the processor's image and in the one that Compose builds, never in the
API's own. It is Debian's, which gets security fixes: each build of the images without a cache installs the newest, so
build and deploy the processor again when Debian fixes one. For local development, install FFmpeg at
`/usr/bin/ffmpeg` or `/usr/local/bin/ffmpeg` and configure the disposable PostgreSQL database described
in [testing](testing.md#backend). From `backend`, run
`dotnet test Ayrport.Tests --filter FullyQualifiedName~AudioPublicationTests`.
