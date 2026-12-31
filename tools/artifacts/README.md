# Local artifact tools

The isolated [builders](../build/README.md) use `artifact.py`. To make a title, use the format's own command instead
([Engines and tools](../../docs/engines.md)).

Use Python 3.10 or newer in an Ayrport checkout. These commands use the standard library and the same preflight checks as the desktop uploader. They work offline.

```sh
python3 -I tools/artifacts/artifact.py init hello
python3 -I tools/artifacts/artifact.py preview hello
python3 -I tools/artifacts/artifact.py pack hello --out hello.zip
python3 -I tools/artifacts/artifact.py check hello.zip
python3 -I tools/artifacts/test_artifact.py
```

Preview opens a loopback server with a disposable copy. Open the printed URL and stop the server with Ctrl+C. Only preview trusted local files. Page scripts execute in the browser. Use the isolated Ayrport player for uploaded code.

Pass a built directory containing `index.html` and relative dependencies, or select one HTML, JS, MJS, UTF-8 text, image, audio or video file. A JS file runs at the end of the body. Add `--label "A lighthouse above a rocky bay"` to describe a picture, and say what the work is with `--action view --category illustration` (repeat `--category` for more). Without them the title is in no category. A directory says it in its own `ayrport-game.json`. For captions, custom controls or multiple files, provide a complete directory. Keep private sources, credentials and development files outside it. Everything in the ZIP is visible to the audience. The tool checks package structure and paths. It cannot check for credentials inside content or guarantee playback of a particular codec.

A single source is limited to 32 MiB, or 2 MiB for plain text. Built directories must fit 512 MiB expanded, 2,000 files and 256 MiB archived. Choose a new output path outside the source. Repeated builds with the same Python and zlib versions produce the same bytes.
