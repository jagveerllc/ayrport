# Reference reader hooks

The [local authoring tool](../README.md) loads the classic browser reader after the bridge and optional hooks. It provides a main element named `reader` and JSON data in `story-data`. Text-only stories work with both hooks omitted. Consult [story.d.ts](../story.d.ts) for type definitions.

## Illustration hook

Expose `StoryArt.mount(container, scene, options)`. The container spans the viewport. Keep focal points toward the right in landscape or above the text in portrait. The reader uses the scene description as the accessible name.

- Read `paused`, `reducedMotion` and `revealed` from options. Call `onReveal()` when the reader uncovers a clue or `onInspect(id)` to inspect an entry in the scene's hotspot inventory.
- Return an object with `setPaused(bool)`, `setReducedMotion(bool)`, `reveal()` and `destroy()`. Make reveal idempotent. A button, a keyboard turn, the audio cue or the scene timer can also reveal the clue.
- Release listeners, timers and animation handles in `destroy()`. Each scene gets a new mount. The reader clears the container between scenes.
- Create layered SVG geometry with local DOM calls when needed. Images declared on scenes are decoded as image resources in a separate, contained layer. Hide decorative elements from assistive technology. Keep named objects and clue text in the scene inventory.

## Narration hook

The [built-in player](narration.js) fetches scene MP3s on demand. To replace it include `audio/audio.js` in the assets and expose `StoryAudio.mount({ onEnded, onError })`. Return a player with `play(scene, offsetSeconds, rate)`, `getTime()` in seconds, `setRate(rate)`, `pause()`, `stop()` and `destroy()`. Reuse the audio element across scene changes. Reject the play promise if starting fails. Call `onError` for an interruption after playback starts, and `onEnded` only for a completed active track.

Full reading starts silent and self-paced. Listen enables voice across pages. Auto-advance waits for active narration, and always stops at a choice. Excerpts follow the host's sound setting and use scene durations. The host handles replay and continuation.

## Local typefaces

The bundled Latin WOFF2 subsets are Cormorant Garamond 600 roman and italic from `@fontsource/cormorant-garamond` 5.3.1 and Source Serif 4 regular from `@fontsource/source-serif-4` 5.3.2. Both are distributed under the SIL Open Font License 1.1. The [Cormorant notice](fonts/cormorant-garamond-OFL.txt) and [Source Serif notice](fonts/source-serif-4-OFL.txt) travel with the fonts.

The [isolated reader tests](reader.test.mjs) use the same Playwright and Chromium installation as the [browser tests](../test/browser.test.mjs).
