# Ayrport Stories

Create an illustrated story, motion comic, interactive fiction, living storybook, cinematic short or interactive documentary. The reference reader 1.0.0 runs from a self-contained v2 web ZIP. Authors can also build a custom HTML, JavaScript or SVG project using the [publication contract](../../docs/contracts.md#story-packages).

Creator studio's story editor writes the same format in the browser. It opens what these tools build and keeps the parts it has no form for: text that depends on a choice, objects to look at, passages to reveal and paragraph times.

## First project

Use Python 3.10+ from the Ayrport repository root. Install the validator in an isolated environment outside the checkout.

```sh
python3 -m venv /tmp/ayrport-stories
. /tmp/ayrport-stories/bin/activate
python3 -m pip install -r sdk/stories/requirements.txt
python3 sdk/stories/story.py init /tmp/sounding-line --format interactive-fiction
python3 sdk/stories/story.py check /tmp/sounding-line
python3 sdk/stories/story.py preview /tmp/sounding-line --port 8741
```

Open the [full reader](http://127.0.0.1:8741/) or [sample simulator](http://127.0.0.1:8741/bridge/preview.html). Edit `story.json`, then restart the server. Keep the same port to reuse local bookmarks across restarts. Omit the port to select a free one. Use `preview --draft` to work with missing media during production.

**Preview trusted local projects only.** The simulator serves the host and frame on one loopback origin. Creator hooks are executable code. Run uploaded work through Ayrport’s isolated preview origin. The simulator never ships in the release ZIP.

## Start with a template

Use a new directory with a lowercase, hyphenated name for the story’s permanent ID. Omitting `--format` generates a two-scene text exercise. These projects include original editable SVG illustrations.

| Format argument | First example | Feature |
|---|---|---|
| [illustrated-story](templates/illustrated-story/story.json) | Last Collection | Reveal with a silent alternative |
| [motion-comic](templates/motion-comic/story.json) | The Late Edition | Timed panels, sound captions and still mode |
| [interactive-fiction](templates/interactive-fiction/story.json) | The Sounding Line | Reconverging decisions, conditional text and two endings |
| [living-storybook](templates/living-storybook/story.json) | First Batch | Illustrated objects and keyboard inventory |
| [cinematic-short](templates/cinematic-short/story.json) | Updraft | Four stills in two sequences, manual or autoplay |
| [interactive-documentary](templates/interactive-documentary/story.json) | The Day Sky | Diagrams, labels and source text |

[The Lights on Wren Hill](../../examples/web-story/README.md) includes an English narration track and custom artwork. Preview its 30-second excerpt with `/bridge/preview.html?excerpt=blue-window` after running `python3 sdk/stories/story.py preview examples/web-story --port 8741`.

## Write the scene graph

The [schema](story.schema.json) and [types](story.d.ts) cover the author file, bridge and media hooks. The CLI rejects unknown fields and duplicate properties. Use plain text. Keep each ID within 64 lowercase ASCII letters and digits with single hyphens between words.

1. Set `formatVersion` to 1 and supply an ID, title, BCP 47 language, start ID and ordered scenes. Optionally specify `format` and `direction` (`ltr` or `rtl`). The first scene must be the start.
2. Each scene has an ID, title, visual description, text array and duration in seconds. Add a stable `chapterId` and `paragraphIds` for reliable restoration as text changes. The default chapter is the scene. In longer passages with paragraph IDs, **More** advances one screen at a time.
3. Set `next` for a linear transition. Use `choices` with 2–8 labeled destinations for a decision. Omit both fields at an ending. Every scene must be reachable. Cycles are rejected. Readers can use Previous or the path menu to revisit their decisions.
4. Give each choice a unique ID across the story. For reconvergence, use `variants` with an earlier `whenChoiceId` and a replacement `text` array of the same length. The first match wins. Autoplay never chooses.
5. Use `image` for a contained SVG, WebP, PNG or JPEG. Choose `motion` from `none`, `drift` or `rise`. Each optional `hotspots` entry supplies a scene-local ID, label and text. Add `x` and `y` in percent of the image to create an interactive marker. The inventory lists every entry even without coordinates.
6. A single optional `interaction` contains a button label, reveal text and `atSeconds` cue. Selecting Next reveals the same text. Add a local MP3 with `audio`, an optional array of sound descriptions with `captions`, and optional `paragraphCueSeconds` for synchronized highlighting. Provide one cue per paragraph starting at zero and increasing strictly before the scene and recording end. To highlight a sound caption during playback, prefix it with a range in seconds, such as `[2.5–4 s] Bell rings`. All captions remain visible for self-paced reading. The text must carry all essential meaning when silent.
7. Include up to 20 `excerpts`. Each uses a unique slug, title, ordered scene IDs following direct next links, `durationSeconds` equal to their sum (1–120 whole seconds) and a valid destination `routeId`. An excerpt stops before making any choice. Set `suitability` to `general` or `mature` and add single-line `contentNotes` up to 500 characters for mature material. The stricter publication policy governs eligibility.

### Manage revisions and saves

Keep publication IDs, scene IDs, paragraph IDs, choice IDs and excerpt slugs stable. Use a top-level map like `"migrations": {"old-scene": "new-scene"}` to rename a scene. The reader validates the saved trail and choice transitions. When the exact place is gone, the reader can recover a known chapter and hold the original save until **Keep this place**. Foreign, unreadable or unsupported save formats remain untouched.

Local preview stores the full reader’s checkpoint in browser storage. File-based persistence varies by browser. Embedded launches use Ayrport v2 autosave capabilities. Only the host owns preview and guest storage policy. The reader waits for revisions before reporting confirmed progress, retries with the original request key, and shows both positions if another session changed the record. A sample session never loads or writes a bookmark. A continuation with an existing save opens a protected trial until explicitly adopted.

### Include assets and custom behavior

Scene images and audio are added automatically. List other files explicitly in `assets`, including credits and any optional `art/art.css`, `art/art.js` or `audio/audio.js` hooks. Keep a single directory level under `art/` or `audio/` with alphanumeric names, hyphens or underscores. See [illustration and audio interfaces](reader/README.md). The CLI rejects symlinks and missing or empty assets. Only include material cleared for your audience and usage.

## Build and check locally

```sh
python3 sdk/stories/story.py pack /tmp/sounding-line --out /tmp/sounding-line.zip
python3 sdk/stories/story.py standalone /tmp/sounding-line --out /tmp/sounding-line.html
```

The ZIP includes `index.html`, the checked-out Ayrport v2 SDK, reader, bridge, scene data, declared assets, fonts and notices. The generated `ayrport-game.json` uses schema 2 with web runtime and a version 1 story extension. Only the start ID and authorized handoff targets are exported as routes. The archive uses stable paths, order, timestamps and file permissions. Publish the parent and approve individual excerpt revisions in Studio or through the scoped API.

The standalone HTML embeds media, fonts, scripts and license notices. It recognizes CSS-relative assets and exact quoted art paths like `'art/coast.webp'` in `art/art.js`. Projects with dynamic imports, constructed URLs or network requests need their own bundler. Test the output offline before sharing.

## Hosting an excerpt

The [bridge](bridge/bridge.js) exposes `AyrportStories.open(story, { onStatus, onCommand })`. The reader invokes it automatically. Custom readers may use this adapter or follow the public protocol directly.

- A sample launch delivers only a slug, app origin and nonce on a fresh isolated origin. The `ayrport.excerpt.v1` handshake checks the exact source, origin, nonce and slug. The reader sends `hello`, waits for `initialize` with paused, muted and reduced-motion flags, then sends `ready` and `started`.
- The host can send `pause`, `resume`, `mute`, `restart` or `dispose`. A neutral `finished` holds the card until the host offers Continue reading, Replay or Next. No sample gains a game save or reward channel.
- When the host authorizes Continue, the same publication’s full launch selects the current excerpt by slug. The reader resolves the declared destination. It accepts no arbitrary URL or raw state. Full controls use an authenticated `story.control` event on the v2 bridge with `data.type` set to `listen`, `restart`, `pause`, `resume` or `dispose`.
- A full reader that can change playback speed calls `session.ready({playbackSpeed: true})`. This sends a `storySpeed` lifecycle signal immediately before `ready`. Handle `{type: 'speed', rate: 1.25}` in `onCommand` before listening starts and when the reader changes speed. Supported rates run from 0.5 to 2 in steps of 0.25. Keep bookmark and caption offsets in source seconds. The reference reader offers **Playback speed** in Reading settings when the host does not supply the control, including offline.
- Use isolated launch origins as described in [self-hosting](../../docs/self-hosting.md). When cross-site Web Storage is blocked, the authenticated story bootstrap can pass the v2 origin and nonce by fragment. The reference reader validates both and clears the fragment. Launch file delivery still requires the session cookie. Ayrport enforces access and withdrawal.

## Verify

Run tests from the repository root. Install the Playwright dependencies once in `test/e2e`. Set `BROWSER_EXECUTABLE` to an existing Chromium executable if needed.

```sh
python3 -B -m unittest discover -s sdk/stories -v
node --test sdk/javascript/*.test.mjs sdk/stories/bridge/*.test.mjs
(cd test/e2e && npm ci && npx playwright install chromium)
node --test sdk/stories/reader/*.test.mjs sdk/stories/test/*.test.mjs
```

Set `STORY_SCREENSHOTS` to a directory to retain captures from browser tests. They cover all six templates, guest and member save emulation, branch recovery, large text, caption toggles, timed playback, keyboard navigation and isolated sample handoff.
