# Lantern Run · Kit v1

[Starter project](starter.json) · [JSON Schema](project.schema.json) · [Canvas runtime](../../spa/ayrport/public/studio-kit/v1/lantern.js) · [Winning replay](winning-replay.json)

Edit the JSON or open the starter in Studio's game designer. Move with the arrows or A and D, jump
with Space, W or Up, and retry the full game with R. The on-screen arrows and Jump support simultaneous
touches. In the harbor, run under the right ledge, jump onto it, then jump left to the gold plate.
Run right to the green arch. At the summit, collect three lights and cross the gap before the gate closes.

## Authoring and simulation

Each 20 by 10 room contains ten rows of collision cells. A dot means air and a hash means solid.
Count from zero at the upper left. Each entity occupies an empty cell. Use exactly one spawn and one
exit per room. The next room in array order follows the exit. Keep room IDs stable across edits.
Entity and rule IDs each have their own scope inside a room. The challenge refers to a room by ID.

A platform goes from its cell to a distinct empty endpoint and back, taking 32 ticks per cell along
the longest axis. It supports the player's feet on the way down. A plate rule opens its door when the
player steps on that plate. A collect rule opens its door when a pickup reaches or exceeds the specified
lantern count. A duration of zero holds it open. Timed doors wait until clear to close. A timed
collection gate returns the lights when it closes, so the player can retry. The room can contain
40 entities and 16 rules. Each rule is evaluated once per tick, with no recursion or entity creation.

The [authoring checks](../../spa/ayrport/src/app/features/game-designer/lantern.ts) add ID, occupancy,
reference and count checks to the JSON shape. Text limits in the editor count UTF-16 code units.
The exit warning uses a conservative jump envelope. Timing, headroom and precision still need a
playtest. Each isolated launch validates the data again. The format accepts no user scripts or URLs.

For a local integration, load the trusted classic script on the isolated player origin. Provide a
canvas styled with object-fit contain. Call `startKit(canvas, project, options)`. Options include
`challenge`, `paused`, `muted`, `reducedMotion`, `onFinish({won,score})` and, for the full game,
`level`, `spawn`, `progress` and `onSave(data)`. Saves use checkpoint.v1 and keep the room, checkpoint,
collected IDs and permanently opened doors. Challenges ignore progress and never save.
Use the returned pause(boolean), mute(boolean), restart() and dispose() methods. Restart resets
the attempt, including the timer. Dispose removes all listeners and closes audio.

## Verifying a revision

Run `node --test test/creation/lantern/*.test.mjs` from the repository root with its supported Node
version. Each change in the replay is a pair of tick and held input mask. Apply it before advancing
that tick. Left uses bit 1, right 2 and jump 4. The first tick is 1. Checks record tick, room index,
horizontal center, feet height, score, checkpoint ID and any open door IDs. The simulation uses
96 integer units per cell at 60 ticks per second. The seed controls scenery. Compare simulation
state across devices, since rendering and audio depend on the device.

The Ayrport Authors created this starter, pixel art, scenery, effects and runtime for revision 1
under the [Apache License 2.0](../LICENSE). They have no third-party assets or runtime dependencies.
The palette and sprite data between the runtime's art markers are pinned in the project by SHA-256.
The full runtime is pinned separately in the build. Keep the [notice](../NOTICE) and license in
redistributions, and mark modified files. The license allows adaptation and commercial use.
