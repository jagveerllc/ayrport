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
| web-v1 | Node 24.22.3 and the pinned Vite 7.3.8 and TypeScript 6.0.3 dependency tree at `spa/ayrport/node_modules`. Resolve the SPA lockfile while building the image. CI builds this target and runs the checks below in it. |
| godot-v1 | Godot 4.7.2.stable.official.ed1daf0bf on PATH, with the official single-threaded release template at `export_templates/4.7.2.stable/web_nothreads_release.zip`. The runner checks its SHA-256. The Ayrport format's add-on for Godot at `addons/ayrport`, from the package `ayrport`. |
| play-v1 | As web-v1, which brings the format's command and what drives a browser, and Chromium at `BROWSER_EXECUTABLE`. Its own sandbox has to work for the user of the job: see [Play](#job-interface). |

Use a read-only root and source, a private temporary directory, a fresh empty output mount, no credentials, and no network. Never execute the project in the API, grant it a Docker socket, or reuse its writable mounts. The coordinator must reject nonzero exits, timeouts and incomplete results. Use an absolute path to the interpreter when configuring a job image.

## Job interface

```sh
python3 -I /opt/ayrport/tools/build/run.py web-v1 /input /output
python3 -I /opt/ayrport/tools/build/run.py godot-v1 /input /output
python3 -I /opt/ayrport/tools/build/run.py play-v1 /input /output
```

Choose one command per job. Source trees may contain up to 1,000 ordinary files with a combined size of 256 MiB and 64 MiB per file. What the build makes has at most 1,000 files of up to 64 MiB each and 128 MiB together, counted as a ZIP without compression. Install no project dependencies. Send a directory containing the project files, without a surrounding ZIP or private export metadata. Keep originals in Studio.

- **Web** starts at `index.html`. Use local relative imports, including lazy modules. As in Vite, a name that begins with a slash is in the project's folder, and what is in `public/` comes out as it is. Vite compiles the reachable application with a relative base, without source maps. TypeScript checking is limited to transpilation diagnostics. Bundled dependencies must be part of the reviewed source. No project build scripts, package installation, Vite config, TypeScript config or custom PostCSS plugins are supported. Node's permission model lets the compiler read only the project and itself, so that no name in a project takes in a file of the worker. An address on the internet stays as it is: the job has no network, and Studio's check says that a work doesn't load from there.
- **Godot** starts at `project.godot`. The game is exported by the [Ayrport format's add-on](https://github.com/jagveerllc/ayr/tree/main/packages/godot), as on a maker's own computer: with the project's own copy of it and the settings of its export preset, and otherwise with the copy in the image and a preset for everything in the project. The editor cache and generated UIDs stay in temporary storage. Commit original UIDs alongside the source.
- **What comes out** of a web project is only what the compiler made, and `public/`. Out of a Godot project come all files of the `.ayr` file, with its complete `ayr.json`. Links, hidden files, names that aren't portable and an empty `index.html` stop the build.
- **What is wrong** goes to standard error, for the maker of the project: which file has a mistake, what the add-on refuses, and that a build was stopped because it took too long. The project can have written it, so show it as plain text and keep it out of logs.
- **Play** takes a work that is ready in `work/`, without its `source/`, and `test.json`: `{"route": …, "seconds": 45}` with the steps of the format's `ayrport test --route`, or `null`, and how long it is tried without them. It plays the work and its previews to the end, on a computer's screen and on a phone's at the same time, and writes the `runs` of that command's report to `report.json`. After 100 seconds the work, and after one and a half times its `seconds` and ten more a preview, counts as one that doesn't end. A preview that the 150 seconds for everything have no room for is left out. The work runs in the format's own player, which gives it no network and no address of its own. The job is refused when Chromium can't use its own sandbox, and Studio then checks a result only as a file, and says so. That sandbox needs a user namespace, which the filter of system calls of Docker and Kubernetes holds back from a job without capabilities, also under gVisor. So this recipe, and no other, has [a filter of its own](../../deploy/artifact-builds/README.md#the-filter-for-play-v1).

## Trusted fixture checks

Run `python3 -I tools/build/test_runner.py` against the bundled [fixtures](fixtures). Set `BROWSER_EXECUTABLE`, as a user other than root, to play a small work too, and for the interactive check, which verifies that the first button press loads a local lazy chunk exactly once. The suite compares outputs from two builds, checks what is refused before a build and after it, and tries to take in files from outside a project. Set `TEST_GODOT=1` with the pinned tools installed to build the Godot fixture too.
