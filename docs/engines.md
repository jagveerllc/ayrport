---
title: Engine guide
description: "How to turn a web export of Godot, Unity, Phaser, Defold, Construct or GameMaker into an .ayr file that plays everywhere."
---

Ayrport plays every game that runs as a web page in one `.ayr` file. This guide says what each export must allow for, then has the settings for
[Godot](#godot), [Unity](#unity), [Phaser](#phaser), [Defold](#defold), [Construct](#construct) and [GameMaker](#gamemaker). Try the result in a
[private preview](publishing.md#4-try-the-private-preview) on each device you support: input, sound, loading and a second start.

Godot 4.7.2 is checked with its add-on. Unity 6.6, Phaser 4.3 and Defold 1.14 ran at the address of a title on Ayrport, with its rules for the network and for scripts. Construct and
GameMaker are described from their documentation and haven't been checked with a build.

## From an export to a file

Put a contents list, `ayr.json`, and a cover beside the exported `index.html`:

```json
{
  "version": "1.0.0",
  "title": "Moon Run",
  "description": "Run across the moon before the sun comes up.",
  "language": "en",
  "creators": [{ "name": "Mara Example" }],
  "cover": { "file": "cover.png", "alt": "A runner on a gray plain below the earth" },
  "entry": "index.html",
  "action": "play",
  "categories": ["game"],
  "display": { "layout": "wide", "inputs": ["keyboard", "touch"] },
  "requires": ["wasm", "webgl2"],
  "uses": ["saves"]
}
```

`ayrport pack <folder>`, the format's command, makes the file. The first time it stops and gives you an `id` for the list, which every version of the game
keeps. `ayrport test <folder>` plays the game and says what is wrong. The command and its guide are in the format's repository, which [NOTICE](../NOTICE) names. The [format](https://ayrport.org/format/) explains every member.
Then [upload the file](publishing.md).

## What every export needs

**Everything in the file.** All that the game loads is in its folder and is named by a relative address. At most 2,000 files, 256 MiB in the `.ayr` file and 512 MiB unpacked.

**Uncompressed build files.** Don't compress the build yourself (`.br` or `.gz` files that expect a `Content-Encoding` header from the
server). Ayrport sends Brotli copies of everything that gets smaller by it.

**One thread.** `SharedArrayBuffer` and WebAssembly with threads don't work. Use the engine's export for one thread.

**Shared libraries.** Keep the engine in your file. If your host [approves a shared library](configuration.md#shared-libraries), Ayrport sends one public copy of it for
all games, so the next game starts sooner. This works by itself when the file is the same byte for byte, such as Godot's `index.wasm` from the official
export template. A JavaScript module that finds other files through `import.meta.url` can break this way: bundle it first.

**No network and no code from text.** A game reaches only its own files.

| Allowed | Refused |
| --- | --- |
| Scripts and styles from the game's files, inline `<script>` and `<style>`, scripts from `blob:` addresses | `eval()`, `new Function()` and text passed to `setTimeout` |
| WebAssembly | CDNs, web fonts from elsewhere, analytics, ads and your own servers |
| Workers from the game's files | Shared workers, service workers, and workers from `blob:` addresses |
| Pictures, sound, films, fonts and `fetch()` from the game's files, `data:` and `blob:` | Everything from another address |

An action of an engine that runs a text as JavaScript fails with an `EvalError` in the browser's console. Call JavaScript that is part of the export instead. For several
players there are [rooms](game-services.md#rooms).

**The player's frame.** Full screen, pointer lock, gamepads and sound work. Windows, dialogs, downloads, sending forms, the camera, the microphone and the location
don't. Ayrport has a button for the full screen, and the game has the keyboard when it starts. On phones and tablets the frame fills the
screen inside its safe area, with a small tab for Ayrport's controls at the edge. Fit the game to its frame and follow its size: it changes when somebody turns the phone.

**Storage starts empty each time.** Every start has an address of its own, so `localStorage`, IndexedDB and caches are empty then. Keep
progress in [saves](game-services.md#saves).

**Loading and ready.** Say how much is loaded and when the first scene can be played, or people look at a black frame. Each engine below shows where.

## Saves, scores and loading in JavaScript

Copy `ayrport.js`, the format's SDK, beside `index.html`. Most engines start from a script of their own, so connect before it and keep the player where the
game finds it:

```html
<script type="module">
  import { connect } from './ayrport.js';
  const preview = new URLSearchParams(location.search).get('preview');
  window.player = await connect({ preview });
  player.follow(({ paused, audible }) => { /* stop the engine while paused, sound only while audible */ });
  startTheEngine();
</script>
```

`player.loading(fraction)` and `player.ready()` tell how far it is. `await player.saves.load('main')` and `await player.saves.save('main', data)` keep progress, for visitors
too. [Saves, scores and other services](game-services.md) has the rest.

## Godot

Checked with Godot 4.7.2 and the format's **Godot add-on**, which exports straight to `.ayr`. It is in the format's repository, which [NOTICE](../NOTICE) names, with its guide.

1. Unzip the add-on into your project and turn on **Ayrport** in **Project > Project Settings > Plugins**.
2. In **Project > Export**, add **Ayrport (.ayr)**, fill in what the file says about the game, and export. Use the **Compatibility** renderer.

The add-on reports how far the game has loaded, stops it during a pause and keeps `user://` in the player's saves, so a game needs no code for these. Scores, achievements and
the rest are functions of `Ayrport` in GDScript.

## Unity

Checked with Unity 6.6 (6000.6), Web platform, WebGL 2, one thread.

In **Player Settings > Web > Publishing Settings**:

- **Compression Format: Disabled.** With Brotli or Gzip, Unity's loader expects a `Content-Encoding` header that only a server set up for it sends, and the game stops
  with an error. If you must keep a compressed build, turn on **Decompression Fallback**, which loads more slowly.
- **Data Caching: off.** The loader's cache is empty at every start, so it only costs a second copy of the data.
- **Enable Native C/C++ Multithreading: off** (the default).

**Loading and ready.** In the `index.html` of your WebGL template (`Assets/WebGLTemplates/<Template>/`), start Unity in the place of `startTheEngine()`
[above](#saves-scores-and-loading-in-javascript):

```js
window.unityInstance = await createUnityInstance(canvas, config, (progress) => player.loading(progress));
player.ready();
```

**Saves.** `PlayerPrefs` and `Application.persistentDataPath` start empty each time. Call the saves from a `.jslib` plugin and answer the game with `SendMessage`:

```js
// Assets/Plugins/Ayrport.jslib
mergeInto(LibraryManager.library, {
  AyrportLoad: function (slot, gameObject, method) {
    var name = UTF8ToString(slot), target = UTF8ToString(gameObject), callback = UTF8ToString(method);
    player.saves.load(name).then(
      function (save) { unityInstance.SendMessage(target, callback, save ? JSON.stringify(save.data) : ''); },
      function () { unityInstance.SendMessage(target, callback, ''); });
  },
});
```

```csharp
[DllImport("__Internal")] private static extern void AyrportLoad(string slot, string gameObject, string method);
```

Saving works the same way, with `player.saves.save(name, JSON.parse(UTF8ToString(data)))`.

## Phaser

Checked with Phaser 4.3 (WebGL and Web Audio).

- Put Phaser into the folder (`phaser.min.js` from the npm package, or what your bundler makes), not a link to a CDN.
- With a bundler, build with relative addresses (Vite: `base: './'`), for production. Development builds often need `eval`.

```html
<script src="phaser.min.js"></script>
<script type="module">
  import { connect } from './ayrport.js';
  const player = await connect({ preview: new URLSearchParams(location.search).get('preview') });
  const save = await player.saves.load('main').catch(() => null);
  class Main extends Phaser.Scene {
    preload() {
      this.load.on('progress', (value) => player.loading(value));
      this.load.image('runner', 'assets/runner.png');
    }
    create() {
      this.level = save?.data?.level ?? 1;
      player.ready();
    }
  }
  const game = new Phaser.Game({ type: Phaser.AUTO, width: 960, height: 600, scene: Main });
  player.follow(({ paused, audible }) => {
    if (paused) game.pause(); else game.resume();
    game.sound.mute = !audible;
  });
</script>
```

## Defold

Checked with Defold 1.14.1: **Project > Bundle > HTML5 Application**, architecture `wasm-web`. Put `ayr.json` and the cover into the bundle's folder and pack it.

`html5.run()` runs a text, which is refused with an `EvalError`. Call JavaScript from the library of a native extension instead.

**Loading and ready.** Give the bundle a copy of `builtins/manifests/web/engine_template.html`, and `ayrport.js` as a bundle resource (`res/web/ayrport.js`):

```ini
[project]
bundle_resources = /res

[html5]
htmlfile = /web/ayrport.html
```

In the copy, connect before the engine loads, and set two parameters of the loader in the script `engine-setup`:

```js
CUSTOM_PARAMETERS.update_progress = function (percent) { player.loading(percent / 100); };
CUSTOM_PARAMETERS.start_success = function () { player.ready(); };
```

**Saves.** What `sys.save()` writes is gone at the next start. Call `player.saves` from a native extension.

## Construct

Not yet checked with a build. In the **Web (HTML5)** export:

- Turn **Offline support** off: it adds a service worker, which is refused.
- What the **Local Storage** object keeps is gone at the next start. Call `player.saves` from a script and keep the game's state as JSON.
- Write JavaScript in script files or script blocks, not in the Browser object's **Execute JavaScript** action, which runs a text.
- Add `ayrport.js` to the project's files and import it in a script, for loading, `ready()` and the saves.

## GameMaker

Not yet checked with a build. Use the **HTML5** target. GX.games builds are for another website.

- Files (`ini_open`, `buffer_save`, `file_text_*`) are in the browser's `localStorage`, which starts empty each time. Use an included file as the game's
  `index.html` (an option of the HTML5 game). Before the engine starts there, write the keys of the last save into `localStorage`, and save them again whenever the game has written a file.
- Call `player.ready()` from a JavaScript extension once the first room starts.
