---
title: Game services SDK
description: "The game SDK's reference: saves, preferences, scores, achievements, player names, rooms, live events, limits and error codes."
---

Include [`ayrport.v2.js`](../sdk/javascript/ayrport.v2.js) in the final ZIP and load it before
your own scripts. A schema 3 release can use the v2 player bridge. No file is injected at
upload time. The [manifest](artifacts.md#access-and-storage) can list the services in `capabilities`, for information only.
Use an authorized full launch to exercise live services. Draft tests do not expose them.

```html
<script src="ayrport.v2.js"></script>
<script type="module" src="game.mjs"></script>
```

The script exposes `window.Ayrport`. TypeScript games get its types from
[`ayrport.v2.d.ts`](../sdk/javascript/ayrport.v2.d.ts) (a global declaration: reference it with
`/// <reference path="ayrport.v2.d.ts" />` or list it in the tsconfig's `files`). It discovers the host from the
trusted launch bootstrap. No hostname, API key, account token, game ID or player subject belongs in
game code. Service requests return promises and reject with an `Error` carrying a `code`. Loading and ready
signals, event subscription and `storage.stop()` are synchronous.

```js
const capabilities = await Ayrport.capabilities();
if (capabilities.canSave) {
  const saved = await Ayrport.saves.load({ slot: 'main' });
  await Ayrport.saves.save({
    slot: 'main', data: { level: 3 }, expectedRevision: saved?.revision ?? null,
    requestKey: crypto.randomUUID(),
  });
}
if (capabilities.canSubmitScores) {
  await Ayrport.scores.submit({ board: 'highscores', score: 1250 });
  const best = await Ayrport.scores.mine({ board: 'highscores' });
  const board = await Ayrport.scores.leaderboard({ board: 'highscores' });
}
if (capabilities.canAchievements) {
  const unlock = await Ayrport.achievements.unlock('first_win');
}
```

Check `capabilities.canSave`, `canPreferences`, `canSubmitScores`, `canAchievements` and
`canMultiplayer` before offering action buttons. These describe the signed-in launch; the server
still rechecks live access on every operation. Anonymous players can play but cannot use these
services. Their browser can keep one autosave (`canAutosaveLocally`) and their settings
(`canPreferencesLocally`).
For signed-in players, `await Ayrport.player()` returns a game-specific `playerId` and a `name` (null by default).
`capabilities.multiplayer` describes the transport limits, not guaranteed server uptime.

## Loading and ready

```js
Ayrport.game.loadingProgress(0);   // as your loader starts
loader.onProgress = (fraction) => Ayrport.game.loadingProgress(fraction);
// ...assets loaded, first frame drawn, the player can press a key:
Ayrport.game.ready();
```

At 100% Ayrport replaces the loading bar with a startup notice, a spinner and the game's first gallery
illustration if available. After five seconds, **Show game** lets players dismiss the artwork while the
notice remains. The loading display disappears on `ready()` or after 30 seconds without a progress update.

Call `ready()` when the first frame is playable. Ayrport measures load time from the frame's navigation
to the game until this call, even if the display has already disappeared. Without `ready()`, no load time
is recorded. The game's studio page shows the median load time and the time 9 in 10 plays load within.
Both signals work for guests and require no capability.

They are fire and forget: nothing answers them, and they do nothing outside Ayrport. `loadingProgress(fraction)`
takes a finite number (anything else throws a `TypeError`), clamps it to 0..1 and sends whole percents that go up,
so calling it on every loader tick costs nothing; it returns whether that call sent one. Only the first `ready()`
counts, and progress after it is ignored. The host applies the same rules to whatever a frame posts, and sends
nothing back. On the wire each is `{protocol:"ayrport.bridge", version:2, type:"lifecycle", event:"loading",
progress, nonce}` or `{..., event:"ready", nonce}`, with no other fields.

The SDK also tells Ayrport where a script of the game failed, uncaught errors and rejected promises alike: the browser's name for
the error, the file, the line and the column. The game's studio page lists the places with the most plays. The text of an error
stays in the game, because it can contain what a player typed. You don't call anything for it: load the SDK before your own scripts.

## Autosave

To resume a run, use the dedicated `autosave` slot with v2. Check it separately from manual slots,
settings and records. Save at meaningful checkpoints, periodically while progress changes, and on
focus loss. Closing a tab can stop a final write before it reaches the host.

```js
const { canSave, canAutosaveLocally } = await Ayrport.capabilities();
if (canSave || canAutosaveLocally) {
  const slot = 'autosave';
  const checkpoint = await Ayrport.saves.load({ slot });
  if (checkpoint) restoreValidatedProgress(checkpoint.data);
  let revision = checkpoint?.revision ?? null;
  // Send one snapshot at a time. Reuse the entire request for a transient retry.
  async function saveProgress(data) {
    const request = { slot, data, expectedRevision: revision, requestKey: crypto.randomUUID() };
    const saved = await Ayrport.saves.save(request);
    revision = saved.revision;
  }
  onCheckpoint(saveProgress);
}
```

When both are false, nothing can be saved: tell the player so. When a save fails, keep the unsaved progress in memory, try
again, and say that it is saved only after a write succeeded.

The game supplies the checkpoint callback, serialization and validation. On `conflict`, ask the
player how to handle the newer save before replacing it. The player bar shows the last confirmed
checkpoint, a pending write or a failure. A record or manual save cannot replace the autosave
indicator once the game has accessed that slot.

- With `canSave`, this is one of the ten normal cloud slots. For interrupted, keyed updates to an
  existing checkpoint, the host can retry on the next launch after verifying the same account,
  game, preview mode, access and current revision. It never automatically replays a first create.
  An update that the server refuses is dropped, and the game loads the last confirmed checkpoint.
- `canAutosaveLocally` is optional. When true, a guest can use only `saves.load`, `saves.save` and
  `saves.delete` on `autosave` in the trusted player's browser storage. The same 1 MiB limit and
  revision checks apply. There is no slot list or preview access. The latest guest
  request key supports an identical retry. When the player signs in, Ayrport offers to move this save
  to `autosave` in their account, so load a guest's save the same way as an account's. This storage is shared by guests using the same browser
  profile and can be blocked, cleared or evicted.

## Keeping localStorage

Every launch runs on an origin of its own, so the game's `localStorage` starts empty each time and nothing it wrote
there survives to the next launch. For a game that keeps its progress in `localStorage` (many engines' web exports do),
`Ayrport.storage.mirror()` keeps those keys in a cloud save for signed-in players. Call it before the game first
reads `localStorage`, and start the game once it settles:

```html
<script src="ayrport.v2.js"></script>
<script type="module">
  await Ayrport.storage.mirror({ keys: 'mygame.' });  // every key starting with "mygame."
  await import('./game.mjs');                         // the game reads its saved keys as usual
</script>
```

- **Restore**: the saved keys are written into `localStorage` before the promise settles, over any value the game set
  earlier. It resolves `{ mirrored: true, restored }` (how many keys came back) or `{ mirrored: false, restored: 0,
  reason }`: `unavailable` outside Ayrport, `no-cloud-saves` for guests and launches without saves, `slot-in-use`
  when the slot holds a save the mirror didn't write, `storage-blocked` or `storage-full` when the browser refuses
  `localStorage`, or the error code of the request that failed. Start the game either way: without a mirror its
  `localStorage` simply lasts as long as the page.
- **Automatic saves** start one second after the first detected change. `setItem`, `removeItem` and `clear`
  signal changes immediately. A poll every five seconds also catches plain assignments. After a save, the mirror
  waits five seconds before scheduling another, doubling the wait on failure up to a minute. Hiding or leaving
  the page triggers a best-effort save. Closing the game can still lose recent changes.
- **Checkpoints** can use `await Ayrport.storage.flush()` before leaving a level. It waits for any write in
  progress, then checks the latest keys and saves any remaining changes without waiting for the timer. It returns
  true even when already up to date, false if the mirror isn't running, and rejects if the final write fails.
  Handle failures before showing a saved confirmation. `Ayrport.storage.stop()` stops the mirror without saving.
- **Options**: `keys` is a prefix (default `''`, every key) or a function that takes a key and returns true to keep
  it; `slot` names the save slot (default `ayrport-storage`, which counts toward the game's 10 slots: don't use that
  name for anything else); `onError(error)` hears about saves that failed (by default they are logged).
  `too-large` means the mirrored keys are over 1 MiB of JSON; the mirror keeps trying as they change.
- **Two tabs or devices**: each save names the revision it read. If another one saved in between, the mirror reads
  that save, keeps the keys this page changed since and takes every other key from the saved copy (writing them into
  `localStorage`), then saves on top of it.

The save is an ordinary slot holding `{ format: "ayrport.localStorage.v1", items: { key: value } }`, so it appears in
the player's saves, export and deletion like any other. The mirror covers `localStorage` only: IndexedDB, the Cache API
and cookies start empty on every launch as well, and Godot's `user://` (IndexedDB) is described in
[the Godot add-on's README](../sdk/godot/README.md#godots-user).

## Player preferences

```js
const { canPreferences, canPreferencesLocally } = await Ayrport.capabilities();
if (canPreferences || canPreferencesLocally) {
  const preferences = await Ayrport.preferences.load();
  // Apply saved values on top of the game's defaults.
  await Ayrport.preferences.update({ patch: { musicVolume: 0.4, muted: false } });
  // Reset one setting to the game's default without disturbing other settings:
  await Ayrport.preferences.update({ patch: { musicVolume: null } });
}
```

`preferences.load()` and `preferences.update({patch})` return
`{data, revision, updatedAt}`. A player with no preferences receives
`{data:{}, revision:0, updatedAt:null}`. Preferences are durable per authenticated
player and game, separate from progress/save slots, and shared across releases and
publisher preview. The host selects the user and game; neither can be supplied by game code.
Unavailable standalone launches fail with `unavailable`.

Anonymous launches report `canPreferences:false`. When they also report `canPreferencesLocally:true`, the
same two calls work, with the same limits and answers: the trusted player keeps the settings in this
browser, for this game, and they are there on the next visit. They are shared by guests using the same
browser profile, can be cleared or evicted, and don't move to an account at sign-in. Without that
capability (a private preview, or a browser that blocks storage) the calls fail.

For signed-in players, patches merge **top-level changed keys only** in a PostgreSQL transaction shared by
all API replicas. Concurrent patches to distinct keys preserve both changes; the last
committed update to the same key wins. Null deletes a setting. Other values are booleans,
finite numbers, or strings up to 128 UTF-16 code units. Arrays and nested objects are
not supported. Keys match `[A-Za-z][A-Za-z0-9_-]{0,31}`; `constructor` and `prototype`
are reserved. Both a patch and the merged settings object must fit within 4 KiB UTF-8
JSON and 32 keys. Violations fail with `invalid-preferences` without changing data.

The increasing revision is an observation marker, not a write precondition. Repeating
a patch that changes nothing preserves its revision/timestamp. Debounce sliders,
serialize writes, and send only dirty keys; sending a stale full object can overwrite
another tab's intent. Retain local changes on failures and avoid blindly replaying old
writes after a newer change. Defaults and preference-specific ranges belong to the game.
Do not put progress, credentials, or personal account data in preferences.

## Saved games and scores

- `saves.load({slot})`: save with `data`, `revision`, `updatedAt`, or null.
- `saves.save({slot,data,expectedRevision,requestKey?})`: create with null revision;
  update with the returned revision. Conflicts must be handled explicitly. `data` is any JSON of at
  most 1 MiB and 60 levels deep, and loads exactly as it was saved.
- `saves.list()`, `saves.delete({slot,expectedRevision})`: the slots with their revisions, and removing one.
- `scores.submit({board,score})`: persist the signed-in player's best score. Higher
  wins, or lower on a board the studio set to ascending; worse or repeated submissions
  do not overwrite it. Returns playerId, score, updatedAt (of the best) and `improved`
  (true when this score became the best).
- `scores.mine({board})`: own best score and `rank`, or `{score:null}`.
- `scores.leaderboard({board})`: `{board,title,order,format,decimals,entries,verified:false}`;
  top 50, best first by the board's `order` (`descending` or `ascending`), then earliest
  best-score timestamp, then playerId. Each entry has playerId, score, updatedAt and
  `rank` (1 + the players with a better score: ties share a rank) and `name`, the player's
  handle or null ([player names](#player-names)). Board names use 1–32
  letters/digits/underscores/hyphens. Up to 32 boards per game (published and preview
  together); scores are integers from -1e12 to 1e12.
- `scores.format(score, board)`: the score as the board reads, with no request: pass the
  leaderboard answer (its `format` and `decimals`). `integer` reads 12,345; `time` takes
  milliseconds and reads 1:23.456 (1:02:03.456 past an hour); `decimal` reads the score
  over 10^decimals (1234 with 2 decimals reads 12.34).

Make each board in the studio (Scoreboards), or with a script or an assistant, before players score on it: a score on a
board that the game doesn't have is 404 `unknown-board`. The boards are on the game's public page, so players can't add
any. In a private preview the first score makes its board, "higher wins" and read as integers, up to the 32 (409
`board-limit`). You set a board's title, order and format when you make it, or later. Submit times in
milliseconds and decimals as integers (a 12.34 s time on a decimal board
with 2 decimals is 1234), so no score ever loses precision. Order and format apply immediately.
Players see new custom titles as soon as you save them.

Scores are **client-reported**, not cheat-proof or server-verified. The server guarantees
identity, scope, bounds and persistence; it cannot prove a game actually earned a score.
Competitive rewards or authoritative simulation need a game-specific validation service.
The game's page on Ayrport also shows its published boards: each board's title (or its key made
readable: `best_time` reads "Best time"), its best score in the board's format and number of
players, and the signed-in player's own best and rank. The top ten list names the players who chose to be named. Other players appear anonymously. Name boards for people
to read.
Only the best score is stored, not an unlimited run history. Saves still have 10 slots
and 1 MiB JSON per slot. Preview scores are isolated from published scores.

## Achievements

A game's achievements are defined in the studio (Achievements): up to 100, each with an `id` (1 to 32
letters, digits, `_` or `-`), a name (one line, up to 60 characters), an optional description (one line,
up to 200) and whether it is hidden. Saved changes are visible to players immediately.

- `achievements.unlock(id)`: unlocks it for the signed-in player, once. Answers `{id, name, unlockedAt,
  newlyUnlocked}`: `newlyUnlocked` is true only for the call that unlocked it, and later calls answer the
  first unlock's time, so a game can call it whenever the condition holds. The SDK refuses an id outside the
  pattern with `invalid-achievement` before sending it; an id the game's achievements (as players get them)
  don't have is 404 `unknown-achievement`. When an unlock is new, Ayrport's player shows the player a short
  notice with its name over the game, so the game needn't.
- `achievements.list()`: `{achievements, unlocked, total}`: every achievement in the studio's order with
  `id`, `name`, `description` (or null), `hidden`, `unlocked` and `unlockedAt` (or null). Hidden ones are
  included: the game decides how it shows them.

Unlocks are client-reported like scores. The game's page lists its achievements with the share of its
signed-in players of the last 30 days who have each, and the signed-in player's own unlocks; a hidden one
appears there only to a player who unlocked it. Preview unlocks are kept apart from published ones.
Removing an achievement in the studio keeps players' unlocks, which come back if its id is added again.
Unlocks are deleted with the player's data and with the game.

## Player names

Players are anonymous to games by default: `playerId` is an id of the game's own, different in
every game. A player can choose on Ayrport (**Settings**, **Your data**) to be named: games then get their handle, the one they have in
every app, as `name` from `player()` and in leaderboard entries, and the game's page shows them in its boards' top ten. A
handle is 3 to 40 characters of `a` to `z`, `0` to `9` and `-`, so leave room for it. `name` is null for everyone else, and
in leaderboard entries also for someone who blocked the player or whom the player blocked. Show those players as anonymous.
Don't store a name as an identity: it can change or disappear at any time, while `playerId` stays. Room players carry only
their `playerId`.

## Turn-based rooms

```js
const room = await Ayrport.multiplayer.create();
// Bring another player who has access to this game into it: see "Invite a friend" below.
await Ayrport.multiplayer.invite({ roomId: room.roomId });
await Ayrport.multiplayer.send({
  roomId: room.roomId, requestId: crypto.randomUUID(), data: { type: 'move', square: 4 },
});
let cursor = 0;
const snapshot = await Ayrport.multiplayer.read({ roomId: room.roomId, after: cursor });
cursor = snapshot.cursor;
// Apply snapshot.messages; if resetRequired is true, resynchronize game state with peers.
await Ayrport.multiplayer.leave({ roomId: room.roomId });
```

Rooms return roomId, expiresAt, maxPlayers, players (`{playerId}`), cursor, resetRequired,
and messages (`{sequence,playerId,data}`); players are listed least recently active first.
Create/join/send renew presence; read renews it at most every 10 seconds, so polling reads
without writing. Poll read about once per second while playing, or heartbeat at least every
20 seconds. After 60 seconds without activity a player is no longer listed. Someone whose phone locked or
whose connection dropped is back in with their next call, unless eight others are there by then (`room-full`).
After `leave`, only `join` lets them back in.

A room stays open while somebody is in it, and closes an hour after a player was last there: `expiresAt` moves
along. A game can have 100 open rooms, and a player can have three they created. Past that `create` is refused with
`room-limit` and a sentence to show the player. Joining requires
the unguessable room ID and current game access; there is no public lobby listing yet.
Anyone in a room can send; game code determines turns/roles and validates moves.

Room messages are JSON objects up to 2 KiB UTF-8. The last 64 messages are retained in
PostgreSQL (a row each), with monotonically increasing sequence numbers. Sending serializes
on the room; reading takes no lock. Retry a send with the same
requestId and identical data to avoid duplicates **within that retained window**.
Reusing that ID with different data returns `request-key-reused`. If a client falls behind
the window, `resetRequired` signals that peer/state resynchronization is necessary.
This is a bounded move log, not permanent match storage; use saves for durable player progress.

### Invite a friend

`invite({ roomId })` opens a dialog of Ayrport's over the game, with a button that shares or copies a link. The link
opens the game's player with `?room=`, and the game asks for that room when it starts:

```js
const { canMultiplayer } = await Ayrport.capabilities();
const invitation = canMultiplayer ? await Ayrport.multiplayer.invitation() : null;
if (invitation) await Ayrport.multiplayer.join(invitation); // else show your own menu
```

Someone who isn't signed in is asked to sign in before the game starts, or to play without joining. They need access to
the game too, so for a private game share it with them first. A link in a private preview leads into the preview,
which has rooms of its own. `invite` answers `{ opened: true }` once the dialog is open, not when the link was
sent, and `busy` while the player has another dialog open. Offer it as a button, and release pointer lock first.
Join can still answer `room-not-found` when the room has closed: say so and offer a new one.

## Real-time rooms

Join/create a room first, then open its live transport:

```js
const off = Ayrport.multiplayer.onMessage(({ playerId, data }) => {
  // Apply/interpolate remote game events. Ignore your own playerId if appropriate.
});
const offDisconnect = Ayrport.multiplayer.onDisconnect(() => {
  // Show disconnected state; read the room to catch up, then explicitly connect again.
});
await Ayrport.multiplayer.connect({ roomId });
await Ayrport.multiplayer.broadcast({ type: 'position', x: 10, y: 20 });
await Ayrport.multiplayer.disconnect();
off(); offDisconnect();
```

One live room per trusted player page. The parent maintains the WebSocket and heartbeats,
and exchanges a 30-second, single-use connection ticket in the first socket message.
Tickets never enter the game frame or query strings. OIDC tokens stay in the host app.
The server accepts only the configured app Origin and rechecks room/game access before it sends or
delivers an event: one successful check covers the next 5 seconds, and in a busy room the next check runs before those are
over, while events go on. Lost access ends the connection at its first event after that; heartbeat detects
idle loss. Heartbeats sent more often than every 5 seconds are ignored.

Live events are transient and include the sender's server-derived playerId. They echo to
all connected members, including the sender. There is no replay or delivery acknowledgement;
`broadcast()` resolves when queued by the trusted host, not when peers receive it. Use durable
messages for moves that must survive disconnection. Reconnect explicitly after resynchronizing.
An event has at most 2 KiB of data. A player sends at most 20 events a second, and up to 60 at
once after a quiet moment, so a short stall of the network costs nothing. Above that,
`broadcast()` fails with `rate-limited` and the event isn't sent. A connection that stays above
the rate for 10 seconds, or that falls 480 events behind (everybody in a full room sending 60 at once), is closed. Rooms and messages are shared across
API replicas through PostgreSQL; live fan-out uses LISTEN/NOTIFY.

This supports real-time event relay and client-side interpolation, not authoritative
physics, server game scripts, matchmaking or rollback netcode. Each event incurs PostgreSQL
work, and access checks at most every 5 seconds per connection; benchmark the target game and
concurrency before claiming competitive latency or production capacity. There is no dedicated game-server hosting here.

## Host API and limits

The trusted host calls `POST /api/works/{workId}/services` with `{method,payload}` and its
normal app authentication. Only the host chooses workId, subject and preview partition.
The WebSocket path is `/api/works/{workId}/rooms/{roomId}/socket`. Game-origin `/api` routes
remain blocked and external origins remain disallowed by game CSP. Proxies in front of
Ayrport must forward WebSocket upgrades ([self-hosting](self-hosting.md#websockets-and-proxies)).

Services are limited to 300 authenticated RPCs per minute per player/game. Socket handshakes
are limited to 30/minute per player, counted for the player their ticket names (a handshake
carries no sign-in); one over the limit closes with a policy violation (`rate-limited`) and
leaves its ticket unused. One address may also open at most 300 a minute. These limits are
counted per API replica. Each replica caps live peers at 1000, with eight connections per player and two of them in one
game. Expired rooms and tickets are cleaned periodically. Game deletion cascades scores,
achievement unlocks, rooms, tickets and preferences. Preview rooms cannot join published sessions.
Socket disconnects never imply a move was saved.

The [web demo](../examples/web-game/README.md) includes save, score, durable-room and live-event
controls.

## Errors

Every operation rejects with an `Error` whose `code` is one of these. The SDK and the host answer at once
when they can tell a request is wrong, with the code the server would give. A newer host may add codes, so
keep a default branch.

| Code | From | Means | Retry? |
|---|---|---|---|
| `unavailable` | SDK, host | Not inside Ayrport, or the service couldn't be reached | Later |
| `timeout` | SDK | No answer within 15 s | Later |
| `session-ended` | SDK | The launch ended (the player left or relaunched) | No |
| `busy` | SDK, host | 32 requests already pending, a live connection already opening, or an invitation while another dialog is open | After one settles |
| `unsupported-method` | SDK, host, server | A method this host doesn't offer | No |
| `invalid-request` | SDK, host, server | Unexpected fields, a missing or malformed field, a bad slot, room or request id | No: fix the call |
| `invalid-preferences` | SDK, host, server | A preferences patch outside the [limits](#player-preferences) | No |
| `invalid-score` | host, server | A score that isn't an integer from -1e12 to 1e12 | No |
| `invalid-board` | host, server | A board name outside 1 to 32 letters, digits, `_` or `-` | No |
| `invalid-achievement` | SDK, host, server | An achievement id outside the same pattern | No |
| `invalid-cursor` | host, server | A room cursor that isn't a whole number from 0 | No |
| `invalid-message` | host, server | Room or live data that isn't a JSON object of at most 2 KiB | No |
| `too-large` | SDK, host | A save, or the mirrored `localStorage` keys, over 1 MiB of JSON | No: save less |
| `sign-in-required` | host | A guest launch, or the player signed out | After sign-in |
| `forbidden` | host | Saving isn't allowed for this launch | No |
| `not-found` | server | The game isn't playable any more (unpublished, taken offline, or the player lost access) | No |
| `conflict` | host | The save changed elsewhere since `expectedRevision`, or exists already | After reloading the save |
| `quota-exceeded` | host | The game's 10 save slots are used, or the player has 100 MiB of saves in all titles | No: reuse a slot |
| `request-key-reused` | host, server | A save's `requestKey` or a message's `requestId` reused with different data | No: use a new key |
| `rate-limited` | host, server | Over a rate limit, such as 20 live events a second | Later |
| `unknown-board` | server | A score on a board that the game doesn't have | No: make the board in the studio |
| `board-limit` | server | A preview's score on a 33rd board | No |
| `unknown-achievement` | server | An id the game's achievements don't have | No |
| `room-not-found` | server | No such open room, or the player never joined it or left | No |
| `room-full` | server | The room has eight players | No |
| `room-limit` | server | The game's 100 rooms, or the player's three, are open. The message says which | In a few minutes |
| `not-connected` | host | `broadcast` without an open live connection | After `connect` |
