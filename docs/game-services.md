---
title: Saves, scores and other services
description: "What a game or a story can ask of Ayrport: saves, settings, scores, achievements, the player's name and rooms for several players."
---

A title can keep progress, settings and scores, unlock achievements and call a player by name. These services belong to the
[Ayrport format](https://ayrport.org/format/), so what you write for them works in every player of `.ayr` files, and without one.
Rooms for several players are [Ayrport's own addition](#rooms).

| Service | What it is for |
|---|---|
| `saves` | Progress, in up to 10 slots of 1 MiB |
| `settings` | Small values, such as the volume, that every window and device shares |
| `scores` | The boards in your contents list, with each player's best score |
| `achievements` | The achievements in your contents list |
| `person` | The player's name, when they agreed |

## Use them

Put `ayrport.js`, the format's SDK, into the folder of your title. It and its guide are in the format's repository, which
[NOTICE](../NOTICE) names. The [Godot add-on](engines.md#godot) brings it along.

Name in `ayr.json` what you use. What the title can't do without goes into `requires`, everything else into `uses`:

```json
{
  "uses": ["saves", "scores", "achievements"],
  "boards": [{ "id": "highscores", "title": "High scores", "order": "highest", "format": "number" }],
  "achievements": [{ "id": "first-win", "title": "First win", "description": "Win a round.", "hidden": false }]
}
```

```js
import { connect } from './ayrport.js';

const preview = new URLSearchParams(location.search).get('preview');
const player = await connect({ preview });

const save = await player.saves.load('main').catch(() => null);
start(save?.data);

player.follow(({ paused, audible }) => { /* stand still while paused, sound only while audible */ });
player.ready();

async function endOfRound(score, state) {
  await player.saves.save('main', state);
  await player.scores.submit('highscores', score);
  await player.achievements.unlock('first-win');
  player.finished('won');
}
```

No address, key, account or title ID belongs in your code. `player.has('saves')` says whether a service answers now.

## Who answers

- **For somebody who is signed in**, the account does. Progress is there on every device, and a new version of the title goes on with it.
- **For a visitor**, this browser does, with the same requests and answers. They see only their own scores. When they sign in, Ayrport offers to
  move everything to the account before the next start.
- **In a preview**, nobody does. Every request is answered with `unavailable`.
- **In your own test**, the account does, with scores, achievements and rooms that are kept apart from those of the public title. Saves and settings are the same.

What a visitor keeps lasts until they clear the browser's data.

## Loading and ready

A title that takes long to load says how far it is with `player.loading(0.4)`, and `player.ready()` once the person can begin. Until then
Ayrport shows your cover with a bar. After 30 seconds the person can take the cover away. A title that says neither shows as soon as its
page is loaded.

Ayrport measures the time to `ready()`. The title's page in Studio has the median and the time that 9 of 10 starts stay under.

When a script fails, the SDK says where: the kind of error, the file and the place in it. The page in Studio lists the places that
most people met. The text of an error stays with the player, because it can have something that they typed.

## Saves

- **Save when something happened**, not only at the end. When somebody closes the browser's tab, nothing can be saved any more. When they leave by
  Ayrport's own buttons, the title gets `closing` and up to two seconds.
- The player's bar shows whether progress is saved, on its way or lost. Say that something is saved only after the answer.
- **`conflict`** means that another window or device has saved into this slot. Load it, and go on from there or ask.
- When the connection fails while a save is on its way, a copy stays in the browser for up to seven days. The next start of the title sends it again, if nothing
  newer was saved.
- A player has room for 100 MiB of saves in all titles together. After that the answer is `full`.

`localStorage` and IndexedDB start empty each time, because every start has an address of its own. Keep nothing there that somebody would miss.

## Scores

Scores are whole numbers from -10¹² to 10¹². A `time` is in milliseconds, and a `number` with `decimals: 2` shows 1234 as 12.34. Ayrport keeps the
best score of each player on each board, not a history. The boards show on the title's page, in the order of the file, with the ten best.

A score is what the player's browser says. Ayrport makes sure whose it is and that it fits the board, but can't know whether it was earned. Give
prizes only for what a server of your own has checked.

To empty a board, use **Scores** on the title's page in Studio. A board that a new version leaves out disappears from the page, and its scores
return with it.

## Achievements

`achievements.unlock(id)` unlocks one for good. Call it whenever the condition holds: only the first time counts, and Ayrport tells the player then, so
the title needn't. A title's page shows its achievements with the share of players who have each. One that is `hidden` in the file is only
counted there until the player has it.

## Player names

`person` gives the player's handle, or `null`. Ayrport asks the player before the first start of a title that has `person` in `uses` or `requires`. A yes is for
this title alone. The same yes puts their handle beside their scores, and they can take it back on the title's page or, for all titles
at once, in **Settings**, **Your data**.

Show everybody else as anonymous. Don't use a name to tell players apart: it can change or go away. A visitor and somebody without a handle
have none.

## Rooms

Rooms connect up to eight players of the same title. They are no part of the format, so another player may not have them. Put `ayrport.org:rooms`
into `requires` if the title is nothing without them, otherwise into `uses`, and ask `player.has('ayrport.org:rooms')`. Every player in a room is signed in.

```js
const ROOMS = 'ayrport.org:rooms';
const ask = (what, given) => player.request(`${ROOMS}.${what}`, given);

const invited = await ask('invitation');                  // { roomId }, or null
const room = invited ? await ask('join', invited) : await ask('create');
await ask('invite', { roomId: room.roomId });             // Ayrport shows a link to share
await ask('send', { roomId: room.roomId, requestId: crypto.randomUUID(), data: { move: 4 } });
```

| Request | With | Answer |
|---|---|---|
| `create` | | The room: `roomId`, `expiresAt`, `maxPlayers`, `players`, `cursor`, `resetRequired`, `messages` |
| `join` | `roomId` | The room |
| `read` | `roomId`, `after` | The room with the messages after that `cursor` |
| `send` | `roomId`, `requestId`, `data` | The room. The same `requestId` again sends nothing twice |
| `leave` | `roomId` | |
| `connect` | `roomId` | Live events of this room arrive from now on |
| `emit` | `data` | A live event for everybody who is connected, the sender too |
| `disconnect` | | |
| `invitation` | | The room of the link that the player came with, or `null` |
| `invite` | `roomId` | Opens Ayrport's window with a link. `busy` while something else is open |

**Messages** are for moves that must arrive. A room keeps the last 64, in order. Read about once a second while playing. With
`resetRequired`, the title has missed some and has to ask the others where the game stands. **Live events** are for positions
and the like: `player.on('ayrport.org:rooms.message', ({ playerId, data }) => …)`. Nobody keeps them. When
`ayrport.org:rooms.disconnected` comes, read the room and connect again.

- A message or an event is an object with up to 2 KiB of JSON. A player can send 20 events a second, and 60 at once after a pause. Above that
  the answer is `busy`.
- Somebody who does nothing for 60 seconds is no longer listed, and is back with their next request if there is room. After `leave` only `join` brings them back.
- A room closes an hour after the last player was there. A title can have 100 open rooms, and a player three that they made.
- `playerId` is another one in each title. What a player sends is only what their browser says, so check every move in your code.

There is no list of open rooms, no matchmaking and no server that runs your game.

## Limits and errors

A failed request throws an error with a `code`. The [format's table](https://ayrport.org/format/) says what each means. On Ayrport:

| Code | When |
|---|---|
| `unavailable` | The person signed out, lost access to the title or is in a preview, or the browser keeps nothing for visitors |
| `not-found` | The file has no such board or achievement, or the room is closed |
| `conflict` | Another window has saved into the slot, or a `requestId` was used for something else |
| `too-large` | A save above 1 MiB |
| `full` | Ten slots or 100 MiB of saves are used, the room has eight players, or there are too many rooms |
| `busy` | More than 32 requests are open, or more than 300 were made in a minute |
| `failed` | Nobody knows whether it was done. Try again later |

For what happens between the browser and the server, see [the frame of a title](contracts.md#the-frame-of-a-title).
