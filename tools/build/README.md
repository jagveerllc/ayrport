# Offline build recipes

Only execute a creator's project in an isolated job. Godot imports can run tools supplied by the project. Neither a Vite plugin nor a path check can replace the [worker isolation policy](../../deploy/artifact-builds/README.md). Treat job output as untrusted: the gateway and Ayrport check it again.

## Browser targets

Target a single-threaded browser and include the code needed to run on the main thread.
Private Studio tests enforce `worker-src 'none'` to prevent a worker from outliving the test.
This covers dedicated, shared and service workers. Verify the actual result in Studio before publication.

## Image layout

Build each image from a reviewed, immutable base. Place this tree under `/opt/ayrport`. Include Python 3.10+ and `tools/build/` in each image.

| Profile | Additional files |
| --- | --- |
| web-v1 | Node 24.22.3 and the pinned Vite 7.3.8 and TypeScript 6.0.3 dependency tree at `spa/ayrport/node_modules`. Resolve the SPA lockfile while building the image. |
| godot-v1 | Godot 4.7.2.stable.official.ed1daf0bf on PATH, with the official single-threaded release template at `export_templates/4.7.2.stable/web_nothreads_release.zip`. The runner checks its SHA-256. |
| smoke-v1 | Node 24.22.3, Playwright 1.66.1 from the end-to-end suite at `test/e2e/node_modules` and Chromium at `BROWSER_EXECUTABLE`. Requires working Chromium sandbox support. |

Use a read-only root and source, a private temporary directory, a fresh empty output mount, no credentials, and no network. Never execute the project in the API, grant it a Docker socket, or reuse its writable mounts. The coordinator must reject nonzero exits, timeouts and incomplete results. Use an absolute path to the interpreter when configuring a job image.

## Job interface

```sh
python3 -I /opt/ayrport/tools/build/run.py web-v1 /input /output
python3 -I /opt/ayrport/tools/build/run.py godot-v1 /input /output
python3 -I /opt/ayrport/tools/build/smoke.py /input /output
```

Choose one command per job. Source trees may contain up to 1,000 ordinary files with a combined size of 256 MiB and 64 MiB per file. What the build makes has at most 1,000 files of up to 64 MiB each and 128 MiB together, counted as a ZIP without compression. Install no project dependencies. Send a directory containing the project files, without a surrounding ZIP or private export metadata. Keep originals in Studio.

- **Web** starts at `index.html`. Use local relative imports, including lazy modules. Vite compiles the reachable application with a relative base, without a public directory or source maps. TypeScript checking is limited to transpilation diagnostics. Bundled dependencies must be part of the reviewed source. No project build scripts, package installation, Vite config, TypeScript config, external resource references or custom PostCSS plugins are supported.
- **Godot** starts at `project.godot`. The recipe uses its own export preset, turns off threads, extensions and the PWA, and writes a web build including its WebAssembly runtime and resource pack. The editor cache and generated UIDs stay in temporary storage. Commit original UIDs alongside the source. Engine-generated metadata can vary. Always verify the actual output and promote those same bytes.
- **What comes out** is only what the compiler made. Ayrport adds the project's `ayr.json` and the [files that it names](../../docs/artifacts.md#building-web-and-godot-projects), such as the cover, so changing those needs no build. An `ayr.json` that the compiler made is left out. Links, hidden files, names that aren't portable and an empty `index.html` stop the build.
- **Browser** takes a finished build and writes `smoke.json` with a load status and elapsed milliseconds. Requests are intercepted in memory on an isolated test origin. No live capabilities, account cookies, external traffic or service workers are available. A load check alone cannot establish that a scene is playable. Reject the job when Chromium cannot use its sandbox.

## Trusted fixture checks

Run `python3 -I tools/build/test_runner.py` against the bundled [fixtures](fixtures). Set `BROWSER_EXECUTABLE` for the interactive check, which verifies that the first button press loads a local lazy chunk exactly once. The suite compares outputs from two builds, and checks what is refused before a build and after it. Set `TEST_GODOT=1` with the pinned tools installed to build the Godot fixture too.
