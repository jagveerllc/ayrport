# Pulse Garden audio checks

With the dependencies from `test/e2e` installed, run `node test/artifacts/audio/check.mjs`. Set `BROWSER_EXECUTABLE` to a compatible Chromium binary if needed. The test checks timing within 2 ms, summing stems with a recorded loop, clipping, WAV roundtrip, lock protection, playback and reduced motion.

For a **local experiment only**, use Csound 6.18.1 and append a new output directory to the command. The fixture writes the same score via Web Audio and a fixed sine and triangle instrument to that directory. Use a trusted development checkout. There is no production Csound dependency. The runtime never runs uploaded synthesis scripts.

Before considering a renderer change, have a second person randomize the two WAVs, match listening levels, loop both, check attacks and tails and record preferences with device information. Verify licensing, timing, CPU and memory on target systems. Keep Web Audio until these checks pass.

To customize the starter, edit `score.js`. Each row has 16 eighth notes and each number selects a pitch starting at 1. A zero means silence. Playback edits, locks and local recordings last for the current page session only. All included notes and instruments are original, covered by the repository license. Imported sounds need separate rights and credits. WAV downloads may require a local browser outside the sandboxed player.
