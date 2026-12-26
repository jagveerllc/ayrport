# The Lights on Wren Hill

This private four-scene pilot follows a lighthouse keeper on the last watch.
Turn the pages at your own pace, or choose Listen. Open reading settings
to change text size, reduce motion, adjust narration speed or enable automatic
page turns. A reader can follow the entire story without audio.

In **Window**, wipe the mist from the glass, select **Look closer** or use the
next-page control to reveal the same clue. Arrow keys turn pages. Space
pauses playback.

## Run locally

After [setting up the creator tools](../../sdk/stories/README.md), run from
the Ayrport repository root.

```sh
python3 sdk/stories/story.py preview examples/web-story --port 8741
```

- [Full story](http://127.0.0.1:8741/) opens the logbook or your saved scene.
- [The blue window](http://127.0.0.1:8741/bridge/preview.html?excerpt=blue-window)
  simulates a 30-second Explore sample from Signal and Window. Continue
  reading opens Postcard. If you already have a bookmark, try that scene
  without replacing your place or resume the saved chapter instead.

The [source file](story.json) contains the script, reveal, timings and
excerpt boundary. The voice is synthetic. See the [sound notes](audio/CREDITS.txt)
and [art credits](art/CREDITS.md) for attribution. The ZIP uses experimental
`story` metadata in the manifest. Excerpts run in the local simulator
only. The tools do not publish anything.
