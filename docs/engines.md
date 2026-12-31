---
title: Engine guide
description: "What every web export must allow for, and the export settings for Unity, Godot, Phaser, Defold, Construct and GameMaker."
---

Ayrport plays any game built for the web: a ZIP of static files with an `index.html`. This guide covers what every
export must allow for, then the settings for [Unity](#unity), [Godot](#godot), [Phaser](#phaser), [Defold](#defold),
[Construct](#construct) and [GameMaker](#gamemaker). Export with those settings, put the result in a ZIP, and open its
[private preview](publishing.md#4-try-the-private-preview) on each device you support. Try input, sound, loading and a second
launch there: a preview runs the way the published game will. The package format
itself is in [contracts.md](contracts.md#browser-game-package-and-processing); the services games can call (cloud saves,
scores, rooms, the loading bar) are in [Game services](#game-services).

Checked against Ayrport's game origin (its headers, content policy, Brotli delivery and player frame): Unity 6.6
(WebGL 2), Godot 4.7, Phaser 4.2 and Defold 1.14. Construct and GameMaker are described from their documentation and
have not been checked with a build yet; test their private preview before publishing.

## What every export needs

**A ZIP of built files.** Put `index.html` and the schema 3 release declaration
`ayrport-game.json` at the root. A minimal playable export can use the following.

```json
{"schemaVersion":3,"runtime":"web","entrypoint":"index.html","action":"play","categories":["game"]}
```

Use [the CLI](../tools/artifacts/README.md) for a reproducible ZIP. Declare desired service
capabilities such as `progress` or `scores` explicitly when restricting available services.

Everything the game loads must be in the ZIP, under relative URLs. At most 256 MiB zipped, 512 MiB unpacked and 2,000
files.

**Uncompressed build files.** Don't compress the build yourself (`.br` or `.gz` files that expect the server to send a
`Content-Encoding` header). When a release is published, Ayrport makes Brotli copies of every file that shrinks and
serves them to browsers with `Content-Encoding: br`, so an uncompressed build downloads as small as a compressed one.
ZIP compression of the upload is fine.

**One thread.** Game origins aren't cross-origin isolated, so `SharedArrayBuffer` and threaded WebAssembly builds are
unavailable. Use the engine's single-threaded web export. Private Studio tests block dedicated workers,
shared workers and service workers. Keep a working main-thread path even if the published player permits a dedicated worker.

**Shared libraries.** Keep the engine and dependencies in your ZIP and load them by relative URL.
If your host [approves a shared library](configuration.md#shared-libraries), Ayrport can redirect a
matching file to its public copy. A browser can then reuse it across launches. Existing exports
qualify automatically when the file type and bytes match. Each game still initializes its own
engine and loads its own scenes.

Use standalone files such as Godot's `index.wasm` or a self-contained Three.js build. A module
that resolves imports relative to `import.meta.url` can break after a redirect because its base URL
changes. Bundle such dependencies together before requesting approval. Test your build in a private
preview with the host's settings.

**The content policy.** The default policy for a game includes the following directives.
For approved libraries, Ayrport also permits its [shared host](contracts.md#game-host-and-bridge)
under `connect-src` and, for JavaScript, `script-src`.

```text
default-src 'self' data: blob:; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline';
connect-src 'self' blob: data:; worker-src 'self' blob:; base-uri 'none'; object-src 'none'; form-action 'none'
```

| Allowed | Refused |
| --- | --- |
| Scripts and styles from the game's files, inline `<script>` and `<style>` | `eval()`, `new Function()` and strings passed to `setTimeout` |
| WebAssembly | Scripts loaded from `blob:` URLs |
| Workers from the game's files or `blob:` URLs | External CDNs, hosted web fonts, analytics, ads and your own servers |
| Images, audio, video, fonts and `fetch()` from the game's files, `data:` and `blob:` URLs | Service workers |

An engine feature that evaluates strings of JavaScript (a "run JavaScript" action or node) fails with an `EvalError`
in the browser's console; call JavaScript from code that is part of the export instead. Multiplayer goes through
[Ayrport's rooms](#game-services), not a server of your own.

**The player's frame.** A game runs in a sandboxed frame on an origin of its own for each launch. Fullscreen, pointer
lock, gamepads and audio work. Popups, opening other pages, downloads, forms, the camera, the microphone
and location don't. Ayrport's player has its own fullscreen button, and keyboard focus goes to the game when it starts.
On phones and tablets the frame fills the available screen inside the device's safe area. A small tab on
the edge opens Ayrport controls over the game. Players can move it to the other side. Size the game to
its actual frame and respond to resize events on rotation and when the player switches display modes.

**Storage starts empty on every launch.** Because each launch has its own origin, `localStorage`, IndexedDB, the Cache
API and cookies are empty every time the game starts, and nothing written there is there next time. Keep progress in
[cloud saves](#game-services) for signed-in players, or call `await Ayrport.storage.mirror({ keys: 'mygame.' })`
before reading `localStorage` to mirror keys with your game's prefix. For guests, check
`canAutosaveLocally` and explicitly use the [autosave slot](game-services.md#autosave) through the bridge.
The storage mirror itself requires cloud saves.

**Loading and ready.** Include `ayrport.v2.js`, call `Ayrport.game.loadingProgress(fraction)` while the game
loads and call `Ayrport.game.ready()` when the first scene is playable. Each engine below shows where.
At 100% Ayrport shows a spinner and the first available illustration in the game's gallery until `ready()`.
To choose the artwork, upload an image as **Illustration** under **Logo and gallery** in Creator studio
and move it ahead of other [illustrations](media.md). If the image is missing or fails to load, the player
shows just the startup notice and spinner. See [loading and ready](game-services.md#loading-and-ready)
for timing and controls.

## Game services

For JavaScript games, include the **Game SDK** (`ayrport.v2.js`) beside `index.html`
and load it before your application code. The processor never adds a missing script.
The SDK protocol version is independent of the release schema version.

The player connects the SDK automatically. Keep credentials out of the game. [Godot](#godot) can package the SDK for you.
The SDK is under the Apache License 2.0, so it can go into a game under any license.

```html
<script src="ayrport.v2.js"></script>
<script type="module" src="game.mjs"></script>
```

In your game module, check `await Ayrport.capabilities()` before showing controls.
Guests can play without signing in. Signed-in players can use the available services.

- With `canSave`, load a slot with `await Ayrport.saves.load({ slot: 'main' })`. Pass the returned
  revision as `expectedRevision` when saving, or `null` for a new slot.
- With `canSubmitScores` or `canAchievements`, use the [scoreboard](contracts.md#scoreboards)
  or [achievement](contracts.md#achievements) keys set up in the studio.
- With `canMultiplayer`, create a room with `await Ayrport.multiplayer.create()`.
  `await Ayrport.multiplayer.invite({ roomId })` gives the player a link that brings a friend into it.

Try the [sample game](publishing.md#try-it-with-the-sample-game) in a private preview.
The [game services reference](game-services.md) covers every method, its limits and its error codes.

## Unity

Checked with Unity 6.6 (6000.6), Web platform, WebGL 2, single-threaded.

In **Player Settings > Web > Publishing Settings**:

- **Compression Format: Disabled.** Ayrport compresses the files itself when the release is published. With Brotli or
  Gzip, Unity's loader expects the server to send each file with a matching `Content-Encoding`, which Ayrport doesn't
  do for files that are already compressed, so the game stops with an error about the server's configuration. If you
  must keep a compressed build, turn on **Decompression Fallback**: the loader then decompresses in JavaScript, which
  loads more slowly.
- **Data Caching: off.** The loader's cache lives in the origin's IndexedDB, which is new on every launch, so it never
  helps and only costs a second copy of the data file.
- **Enable Native C/C++ Multithreading: off** (the default), since threads are unavailable.

The Unity 6 and 2022.3 loaders start the game from its own files and need nothing the content policy refuses. Older
loaders that run the framework from a `blob:` URL are refused (`Refused to load the script 'blob:…'` in the console):
upgrade Unity for those.

**Loading and ready.** Put `ayrport.v2.js` in your WebGL template's folder
(`Assets/WebGLTemplates/<Template>/`), load it in the template's `index.html`, and report progress from
`createUnityInstance`:

```html
<script src="ayrport.v2.js"></script>
<script>
  createUnityInstance(canvas, config, (progress) => Ayrport.game.loadingProgress(progress))
    .then((instance) => {
      window.unityInstance = instance;
      Ayrport.game.ready();
    });
</script>
```

**Saves.** Unity keeps `PlayerPrefs` and `Application.persistentDataPath` in IndexedDB, so they start empty on every
launch. Call Ayrport's cloud saves from a `.jslib` plugin and answer the game with `SendMessage`:

```js
// Assets/Plugins/Ayrport.jslib
mergeInto(LibraryManager.library, {
  AyrportLoad: function (slot, gameObject, method) {
    var name = UTF8ToString(slot), target = UTF8ToString(gameObject), callback = UTF8ToString(method);
    Ayrport.saves.load({ slot: name }).then(
      function (save) { unityInstance.SendMessage(target, callback, save ? JSON.stringify(save) : ''); },
      function () { unityInstance.SendMessage(target, callback, ''); });
  },
});
```

```csharp
[DllImport("__Internal")] private static extern void AyrportLoad(string slot, string gameObject, string method);
```

Saving works the same way with `Ayrport.saves.save({ slot, data, expectedRevision })`; keep the `revision` a load
returns and pass it as `expectedRevision` (null for a new save).

## Godot

Checked with Godot 4.7.2. Download the **Godot add-on** from Creator studio and unzip it into your project's folder.
Enable **Ayrport** in **Project → Project Settings → Plugins**. The add-on registers the
`Ayrport` autoload, includes the SDK scripts and `ayrport-game.json` in Web exports and
reports progress from Godot's loading bar.

Use the **Compatibility** renderer and export to `index.html` in an empty folder. In the Web preset:

- **Thread Support: off** (the default since Godot 4.3).
- **Progressive Web App: off**: it registers a service worker, which game origins refuse.

Godot keeps `user://` in IndexedDB, which starts empty on every launch. For cloud saves,
use `await Ayrport.load_save("main")` and `await Ayrport.save("main", data, revision)` in GDScript.
Use an empty revision for a new slot.

## Phaser

Checked with Phaser 4.2 (WebGL and Web Audio). Phaser needs nothing the content policy refuses.

- Ship Phaser inside the ZIP (`phaser.min.js` from the npm package, or your bundler's output), not from a CDN.
- With a bundler, build with relative asset URLs (Vite: `base: './'`) and ship the production build; development
  servers and `eval`-based source maps don't belong in the ZIP.
- Report the loader's progress and the first scene:

```html
<script src="ayrport.v2.js"></script>
<script src="phaser.min.js"></script>
<script type="module">
  await Ayrport.storage.mirror({ keys: 'mygame.' });   // bring back the player's localStorage keys
  class Main extends Phaser.Scene {
    preload() {
      this.load.on('progress', (value) => Ayrport.game.loadingProgress(value));
      this.load.image('player', 'assets/player.png');
    }
    create() {
      // ...
      Ayrport.game.ready();
    }
  }
  new Phaser.Game({ type: Phaser.AUTO, width: 960, height: 600, scene: Main });
</script>
```

Games that keep progress in `localStorage` get it back on every launch through `Ayrport.storage.mirror()`, as above;
it does nothing for guests and outside Ayrport.

## Defold

Checked with Defold 1.14.1: **Project > Bundle > HTML5 Application**, architecture `wasm-web`. Zip the bundle's
folder (its `index.html` inside it), with an `ayrport-game.json` if you like.

Defold runs as it is, with one exception: `html5.run()` evaluates a string, which the content policy refuses (it
returns an `EvalError`). Call JavaScript from a native extension's JavaScript library instead, which is part of the
export.

**Loading and ready.** Give the bundle a copy of Defold's HTML template that loads the SDK, and ship the SDK with the
bundle resources:

```ini
[project]
bundle_resources = /res

[html5]
htmlfile = /web/ayrport.html
```

`res/web/ayrport.v2.js` then lands beside `index.html`, and `web/ayrport.html` is a copy of
`builtins/manifests/web/engine_template.html`.

In the copy, load the SDK before the `engine-setup` script and set two of the loader's parameters there:

```html
<script src="ayrport.v2.js"></script>
<script id='engine-setup' type='text/javascript'>
  CUSTOM_PARAMETERS.update_progress = function (percent) { Ayrport.game.loadingProgress(percent / 100); };
  CUSTOM_PARAMETERS.start_success = function () { Ayrport.game.ready(); };
</script>
```

**Saves.** `sys.save()` writes to IndexedDB, which starts empty on every launch. Keep progress in cloud saves through
a native extension that calls `Ayrport.saves`.

## Construct

Not yet checked with a build. In the **Web (HTML5)** export:

- Turn **Offline support** off. It adds a service worker, which game origins refuse.
- Construct's **Local Storage** object keeps its data in IndexedDB, which starts empty on every launch. Call Ayrport's
  cloud saves from a script (`Ayrport.saves.load` and `Ayrport.saves.save`) and keep the game's state as JSON.
- Use JavaScript in script files or script blocks, which are part of the export, rather than the Browser object's
  **Execute JavaScript** action, which evaluates a string.
- Add `ayrport.v2.js` to the project's files and load it from the export's `index.html` (or import it in a script) to
  report `Ayrport.game.loadingProgress()` and `Ayrport.game.ready()`.

## GameMaker

Not yet checked with a build. Use the **HTML5** target (GX.games builds are for Opera's site).

- GameMaker's HTML5 runner keeps files (`ini_open`, `buffer_save`, `file_text_*`) in the browser's `localStorage`,
  which starts empty on every launch. Use an included file as the game's `index.html` (an HTML5 game option), load
  `ayrport.v2.js` there, and start the runner only once `Ayrport.storage.mirror()` settles, so those files come back
  for signed-in players before the game reads them.
- Call `Ayrport.game.ready()` from a JavaScript extension function once the first room starts.
