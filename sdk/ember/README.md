# Ember Pass · Kit v1

[Editable starter](starter.json) · [JSON Schema](project.schema.json) · [Authoring checks](../../spa/ayrport/src/app/features/game-designer/ember.ts) · [Isolated player](../../spa/ayrport/public/studio-kit/v1/ember.js) · [Winning replay](winning-replay.json)

Fly between the two posts of each arch. The short bar above the controls shows the next
opening and your position. Use the arrow keys or A and D to steer, Space to brake and R
to replay the current course. Drag across the screen in one-thumb mode. In button mode,
hold the left or right third of the screen to steer and the middle third to brake.

- **Ember Pass** teaches the gates. Line up early to let steering assistance centre the
  glider. At the blue flag, steer left. After the second diamond, turn right.
- **Sky Divide** offers a choice. Stay left before the split for speed and three diamonds.
  Stay near the outside edge to dodge the barrier. The lower path on the right offers
  a checkpoint where the next attempt can start.
- **Dusk Slalom** requires a clean run. Watch the striped barriers and brake to time a
  crossing. A single collision ends the attempt here. The earlier courses allow two retries.

A gate earns 100 points, a diamond 250. Cross the finish within the gold time on a clean
attempt from the start for 1,000 points. Other finishes earn 500. The free challenge uses
a single selected course with its own clock and objective. To shorten it, author a separate
course, with the first point at zero and last point at the new finish. A challenge build
includes only that course, its settings and the kit's fixed graphics. It has no save access.

## Editing a course

Apply the schema for structure and the authoring checks for cross-field constraints.
Each of up to eight courses has a stable ID, a name and a hint. Keep IDs stable across
edits. Positions and settings are integers. The road follows a smooth curve through
two to 32 control points in increasing order of distance. Coordinates are metres
downhill (z), lateral displacement (x) and elevation (y). Leave at least 20 m between
points, twice the change in x and three times the change in y. Finish at 80 to 1,000 m.

A marker's z is in metres. Its x, full width and swing are **decimetres** relative to the
centre of the road. The glider's centre must pass within half the width of a gate, pickup
or checkpoint, and outside that interval for a hazard. Moving hazards sweep from x + swing
to x − swing and back over one period in simulation ticks. Markers must be at least 5 m
apart and fit between −40 and +40 dm over the whole motion path. The optional fork locks
the chosen side between its start and end. Keep mandatory gates clear of the fork. A marker
on a branch must stay entirely on that side. The reach check uses maximum lateral travel
at braking speed. At starts and checkpoint retries the glider needs time to build lateral
speed from rest. Playtest tight turns, timing and recovery before release.

Steeper descents add speed. Sharp bends and the approach to a raised branch slow the glider.
Lower grip makes it drift farther to the outside of a bend while coasting. Grip controls
lateral response and acceleration controls recovery after braking. Both range from 1 to 10. Assistance centres the glider once lined up within 30 m of a gate.
Choose a steady or chase camera and one-thumb or button controls for each course.

## Embedding and replay

Load the trusted classic script only on the isolated player origin. Call
`startKit(canvas, project, options)` with a canvas styled with `object-fit: contain`.
The options include `paused`, `muted`, `challenge`, `reducedMotion`, `detail` (high or low),
`controls` (buttons or one-thumb), and `onFinish({ won, score })`. Full runs also support
`onSave(data)`, `progress`, and practice at a specific `level` and gate using
`spawn: {x: gate.x, y: gate.z}`. The returned session has `pause(boolean)`,
`mute(boolean)`, `restart()` and `dispose()`. Low detail reduces resolution, scenery and
draw distance. The WebGL path falls back to software on context loss and rebuilds
graphics resources on restoration. Both paths share the same simulation.

Saves use `course.v1` with course and checkpoint IDs. Resume reconstructs the position
and branch from the current course, with a new score and clock. Removed checkpoints
restart the course. Missing courses and unknown save versions restart the game.
A practice spawn and a challenge never read or write full-game saves.

Replay at 60 ticks per second, using 600 integer units per metre. Each input change
is a pair of tick and held mask, applied before advancing that tick, starting at 1.
Left, right and brake use bits 1, 2 and 4. Bit 8 sets an absolute target, encoded as
`(x + 40) << 4` in the upper bits, with x in decimetres. Checks record tick, zero-based
course index, x, z, score and route (−1 high, 1 low, 0 undivided). The challenge uses
the same inputs through the first finish. A full replay clears all three gold targets.

Check the starter and each challenge with `python3 test/creation/ember/schema.py`
using the JSON Schema validator pinned in [the SDK requirements](../stories/requirements.txt).
Run `node --test test/creation/ember/*.test.mjs` from the repository root on Node 24.
With the SPA and end-to-end test dependencies installed, run
`node test/creation/ember/validation.mjs` to compare the isolated checks against the editor
and `node test/creation/ember/browser.mjs` for Chromium input and WebGL recovery checks.
Set `BROWSER_EXECUTABLE` if using system Chromium. The harness controls frame timestamps
for replay and cannot measure physical phone performance. To refresh the embedded checks
after an authoring change, add `--write` to the validation command, review the generated
code, repeat the checks and update the runtime pin.

The Ayrport Authors created the starter, meshes, colours, effects and player under the
[Apache License 2.0](../LICENSE). They use no third-party art or runtime libraries.
The project pins the palette and cactus silhouette between the art markers with SHA-256.
The separate runtime pin covers the complete renderer, geometry and simulation.
Keep the [notice](../NOTICE) and license when redistributing, and mark modified files.
