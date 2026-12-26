# Ayrport add-on for Godot

`addons/ayrport` gives a Godot 4 game Ayrport's game services v2 (cloud saves, preferences, scores,
achievements, turn-based rooms and live events), reports loading and readiness to Ayrport's player, and packages
every Web export for Ayrport. It is the same SDK as [`ayrport.v2.js`](../javascript/ayrport.v2.js) ([contract](../../docs/game-services.md)),
called from GDScript. Godot 4 (tested with 4.7).

## Set up

1. Copy `addons/ayrport` into your project's `addons/` folder, or unzip the **Godot add-on** from Creator studio in
   the project's folder.
2. **Project → Project Settings → Plugins**: enable **Ayrport**. That registers the autoload `Ayrport`
   (`addons/ayrport/ayrport.gd`) and the export plugin.
3. **Project → Export**: add a **Web** preset. Ayrport plays Web exports with the **Compatibility** renderer,
   **Thread Support** off, and **Progressive Web App** off (game hosts refuse service workers). Export to
   `index.html` in an empty folder.

When the export finishes, the add-on copies `ayrport.v2.js` and `ayrport-godot.v2.js` next to `index.html`, loads
them in its `<head>` before the engine, and writes `ayrport-game.json`. The Output panel says
`Ayrport: packaged index.html` (any other page name is an error: Ayrport starts every game at `index.html`).
Zip the folder's **contents** (`index.html` at the root of the ZIP, not inside a
folder) and upload the ZIP in Ayrport's studio. A command-line export does the same:

```sh
mkdir -p build
godot --headless --path my-game --editor --quit
godot --headless --path my-game --export-release Web ../build/index.html
(cd build && zip -r ../my-game.zip .)
```

Godot's own files stay as Godot wrote them: don't compress them yourself (Ayrport serves Brotli copies of large
files by itself).

## Declare optional gamelets

In `project.godot`, put an array of challenge declarations under the `[ayrport]`
section. The export plugin copies this setting into the web manifest. Leaving the
setting out preserves the existing export.

```ini
[ayrport]

gamelets=[{"slug": "short-hop", "title": "Short hop", "objective": "Clear the first room.", "durationSeconds": 25}]
```

Read `Ayrport.gamelet_slug` when your scene starts. An empty string means ordinary
play. For a challenge, select the corresponding level in this project, keep progress
separate and implement the [gamelet lifecycle](../../docs/gamelets.md) in your web shell.
The export plugin declares the levels. Your game owns the rules and completion signal.
The add-on keeps full-game services disabled during Explore play.

## Updating the add-on

Replace the whole `addons/ayrport` directory so the GDScript and browser adapter stay in sync. For example,
`unlock_achievement` and `list_achievements` need an adapter that forwards those calls. Export to an empty
folder, create a fresh ZIP and preview the new release in the studio before activating it.

## Use

Await service calls to get a Dictionary with `{"ok": true, "result": ...}` or
`{"ok": false, "error": {"code": ..., "message": ...}}`. Results are the JSON of the [contract](../../docs/game-services.md),
as Dictionaries and Arrays. Outside Ayrport (in the editor, or a desktop build) service calls return the error
`unavailable`, so the same code runs everywhere; `Ayrport.is_available()` checks whether the browser adapter loaded.
Check `capabilities()` to find out which services this player can use. Someone who isn't signed in can have one save,
the slot `autosave`, which their browser keeps, so a game that saves there works for everyone:

```gdscript
func _ready() -> void:
	var capabilities: Dictionary = await Ayrport.capabilities()
	if not capabilities.get("ok"):
		return  # not inside Ayrport
	_can_save = capabilities.result.canSave or capabilities.result.get("canAutosaveLocally", false)
	if not _can_save:
		return  # progress lasts only while the page is open: say so
	var loaded: Dictionary = await Ayrport.load_save("autosave")
	if loaded.ok and loaded.result != null:
		_revision = loaded.result.revision
		_apply(loaded.result.data)


func _save_progress() -> void:
	if not _can_save:
		return
	var saved: Dictionary = await Ayrport.save("autosave", {"level": _level}, _revision)
	if saved.ok:
		_revision = saved.result.revision
	elif saved.error.code == "conflict":
		_offer_cloud_or_local()  # another device saved first: never overwrite it silently
```

The other slots need an account (`canSave`). When a guest signs in, Ayrport offers to move their `autosave` to it.

| GDScript | Contract |
|---|---|
| `capabilities()`, `player()` | `capabilities`, `getPlayer` |
| `load_save(slot)`, `save(slot, data, expected_revision, request_key)`, `list_slots()`, `delete_save(slot, revision)` | cloud saves (an empty `expected_revision` creates the slot) |
| `load_preferences()`, `update_preferences(patch)` | player preferences, for guests too with `canPreferencesLocally` |
| `submit_score(board, score)`, `my_score(board)`, `leaderboard(board)`; `Ayrport.format_score(score, board)` reads a score as its board does, with no request | scores (`scores.format`) |
| `unlock_achievement(id)`, `list_achievements()` | achievements |
| `create_room()`, `join_room(id)`, `read_room(id, after)`, `send_message(id, data, request_id)`, `leave_room(id)` | turn-based rooms |
| `invitation()`, `invite_to_room(id)` | [inviting a friend](../../docs/game-services.md#invite-a-friend) into a room |
| `connect_realtime(id)`, `broadcast(data)`, `disconnect_realtime()`; signals `multiplayer_message`, `multiplayer_disconnected` | live events |
| `loading_progress(fraction)`, `game_ready()` | loading and ready |

`save()` and `send_message()` make a request key for you; pass your own to retry the same write safely.

## Loading and ready

Ayrport's player shows a loading bar while the engine downloads (the add-on reads the progress of Godot's default
HTML shell) and records each play's load time, which the game's studio page shows. By default the add-on reports the
game ready once the main scene has drawn its first frame. If your game loads more after that (levels, a title
screen's assets), turn **ayrport/lifecycle/report_ready_automatically** off in the project settings, call
`Ayrport.loading_progress(fraction)` while it loads, and `Ayrport.game_ready()` when it can be played.

## Godot's `user://`

Each launch of a game on Ayrport is a new browser origin, so a Web export's `user://` (kept in the browser's
IndexedDB) starts empty every time: nothing written there survives to the next launch. Keep progress in cloud saves
instead: `save()` takes any JSON value up to 1 MiB, so a Dictionary of the game's state, or the text of a
`ConfigFile` (`config.encode_to_text()`, read back with `config.parse()`), fits. Settings such as volume belong in
`update_preferences()`, which also works for guests when `capabilities()` reports `canPreferencesLocally`: their
browser keeps the settings. A guest's progress can be kept in the one slot `autosave` when it reports
`canAutosaveLocally`; otherwise tell them it lasts only while the page is open.

The [cloud save demo](../../examples/cloud-save-demo/README.md) uses this add-on; Ayrport's end-to-end suite
exports it, uploads it and plays it.
