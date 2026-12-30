import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createHash } from "node:crypto";
import {
  challenge,
  starter,
  problems,
  isProject,
} from "../../../spa/ayrport/src/app/features/game-designer/ember.ts";
import runtime from "../../../spa/ayrport/public/studio-kit/v1/ember.js";

const read = (path) =>
  readFileSync(new URL(path, import.meta.url), "utf8").replace(/\r\n?/g, "\n");
const replay = JSON.parse(read("../../../sdk/ember/winning-replay.json"));

test("starter, art and replay are pinned to the browser kit", () => {
  const script = read("../../../spa/ayrport/public/studio-kit/v1/ember.js");
  const art = script.split("// ART START")[1].split("// ART END")[0];
  assert.equal(
    createHash("sha256").update(art).digest("hex"),
    starter().assets.art,
  );
  assert.deepEqual(
    starter(),
    JSON.parse(read("../../../sdk/ember/starter.json")),
  );
  assert.equal(replay.simulation, starter().simulation);
  assert.equal(replay.seed, starter().seed);
});

test("server cases, editor and isolated runner agree on unplayable projects", () => {
  const invalid = JSON.parse(read("../../fixtures/ember-invalid.json"));
  for (const { at, value } of invalid) {
    const p = starter(),
      path = at.split("."),
      field = path.pop();
    path.reduce((o, k) => o[k], p)[field] = value;
    assert.ok(problems(p).length, at);
    assert.equal(runtime.valid(p), false, at);
    assert.throws(() => runtime.simulation(p), /Check the courses/);
  }
});

test("unknown keys, executable references and unbounded structures are refused before launch", () => {
  for (const mutate of [
    (p) => (p.assets.art = "unapproved"),
    (p) => (p.assets.url = "external"),
    (p) => (p.code = "alert()"),
    (p) => (p.bindings.brake = "Escape"),
    (p) => (p.simulation = 2),
    (p) => (p.levels.length = 9),
    (p) => delete p.levels[1],
    (p) => delete p.levels[0].points[0],
    (p) => (p.levels[0].points.length = 33),
    (p) => (p.levels[0].markers.length = 49),
    (p) => (p.levels[0].markers[1].id = "gate-1"),
    (p) => (p.levels[0].markers[1].period = NaN),
    (p) => (p.levels[0].camera = "vr"),
    (p) => (p.levels[0].markers[1].kind = "script"),
    (p) => (p.levels[1].fork.url = "external"),
  ]) {
    const p = starter();
    mutate(p);
    assert.equal(isProject(p), false, mutate.toString());
    assert.equal(runtime.valid(p), false, mutate.toString());
  }
});

function replayRun(timed, detail) {
  const p = timed ? challenge(starter()) : starter(),
    results = [],
    saves = [];
  const run = runtime.simulation(p, {
    detail,
    challenge: timed,
    get progress() {
      assert.equal(timed, false);
    },
    get onSave() {
      assert.equal(timed, false);
      return (value) => saves.push(value);
    },
    onFinish: (result) => results.push(result),
  });
  const changes = new Map(replay.changes),
    s = run.state;
  const expected = timed ? replay.gamelet : replay.full;
  let held = 0;
  for (let tick = 1; tick <= expected.ticks + 100; tick++) {
    held = changes.get(tick) ?? held;
    run.step(held);
    const check = replay.checks.find((c) => c[0] === tick);
    if (check && !(timed && tick >= expected.ticks))
      assert.deepEqual([s.tick, s.level, s.x, s.z, s.score, s.route], check);
  }
  assert.deepEqual(
    s.medals,
    p.levels.map(() => "Gold"),
  );
  assert.equal(s.tick, expected.ticks);
  assert.deepEqual(results, [{ won: true, score: expected.score }]);
  assert.equal(saves.length, timed ? 0 : 3);
  return saves;
}

test("both quality settings win with identical tick-indexed inputs and the gamelet ignores progress", () => {
  for (const timed of [true, false])
    assert.deepEqual(replayRun(timed, "low"), replayRun(timed, "high"));
});

test("low route recovers at the checkpoint, even after edits, and stale IDs fall back safely", () => {
  const p = starter();
  let progress;
  const run = runtime.simulation(p, {
    level: "divide",
    onSave: (data) => (progress = data),
  });
  const target = (dm) => 8 | ((40 + dm) << 4);
  for (let t = 0; t < 700 && !run.state.deaths; t++) run.step(target(20));
  assert.equal(run.state.deaths, 1);
  assert.equal(run.state.z, 145 * 600);
  assert.equal(run.state.route, 1);
  assert.equal(progress.checkpoint, "flag-1");
  p.levels.reverse();
  const flag = p.levels[1].markers.find((m) => m.id === progress.checkpoint);
  flag.z = 151;
  const resumed = runtime.simulation(p, { progress }).state;
  assert.equal(resumed.z, 151 * 600);
  assert.equal(resumed.route, 1);
  flag.id = "renamed";
  assert.equal(runtime.simulation(p, { progress }).state.z, 0);
  p.levels.splice(1, 1);
  assert.equal(runtime.simulation(p, { progress }).state.course.id, "dusk");
});

test("clean runs end on a first collision, ordinary courses allow two retries, and the clock expires", () => {
  for (const [level, expected] of [
    ["rim", 3],
    ["dusk", 1],
  ]) {
    const run = runtime.simulation(starter(), { level });
    for (let t = 0; t < 2000; t++) run.step();
    assert.equal(run.state.status, "lost");
    assert.equal(run.state.deaths, expected);
  }
  const p = starter();
  p.challenge.seconds = 5;
  const run = runtime.simulation(p, { challenge: true });
  for (let t = 0; t < 300; t++) run.step(4);
  assert.equal(run.state.status, "lost");
  assert.equal(run.state.remaining, 0);
  assert.equal(run.state.z, 60 * 600);
});

test("test spawns must name an actual gate on the chosen course", () => {
  const p = starter();
  for (const level of p.levels)
    for (const marker of level.markers) {
      const spawn = { x: marker.x, y: marker.z };
      const start = () => runtime.simulation(p, { level: level.id, spawn });
      if (marker.kind === "gate") assert.equal(start().state.z, marker.z * 600);
      else assert.throws(start);
    }
  assert.throws(() => runtime.simulation(p, { level: "unknown" }));
});

test("a moving barrier crosses its path and hits the glider only within its active width", () => {
  const p = challenge(starter()),
    l = p.levels[0];
  l.clean = true;
  l.assist = false;
  const hazard = {
    ...l.markers[0],
    id: "rock",
    kind: "hazard",
    width: 10,
    x: 0,
    z: 36,
    swing: 20,
    period: 120,
  };
  l.markers = [{ ...l.markers[0], z: 10 }, hazard];
  assert.deepEqual(
    [0, 30, 60, 90, 120].map((t) => runtime.position(hazard, t)),
    [1200, 0, -1200, 0, 1200],
  );
  const run = runtime.simulation(p);
  for (let i = 0; i < 180; i++) run.step(4);
  assert.equal(run.state.status, "playing");
  hazard.z = 30;
  const early = runtime.simulation(p);
  for (let i = 0; i < 180; i++) early.step(4);
  assert.equal(early.state.status, "lost");
  assert.equal(early.state.tick, 150);
});

test("steering reach from the start and from a saved flag matches full braking at every grip", () => {
  for (const restart of [false, true]) {
    for (let grip = 1; grip <= 10; grip++) {
      const p = challenge(starter()),
        l = p.levels[0];
      const flag = l.markers.find((m) => m.kind === "checkpoint");
      const gate = l.markers[0];
      Object.assign(gate, { z: (restart ? flag.z : 0) + 5, x: 34, width: 8 });
      Object.assign(l, {
        grip,
        assist: false,
        markers: restart ? [flag, gate] : [gate],
      });
      const progress = restart
        ? { schema: p.progression, level: l.id, checkpoint: flag.id }
        : undefined;
      assert.match(problems(p).join(), /Unreachable gate/);
      assert.equal(runtime.valid(p), false);
      // Measure the furthest position the actual integrator can reach in 5 m.
      gate.x = 0;
      gate.width = 80;
      const drive = () => {
        const run = runtime.simulation(p, { progress });
        for (let tick = 0; tick < 25; tick++) run.step(2 | 4);
        assert.equal(run.state.gates, 1);
        return run.state.x;
      };
      const limit = drive();
      gate.width = 8;
      gate.x = Math.floor(limit / 60) + 4;
      assert.equal(drive(), limit);
      gate.x++;
      assert.match(problems(p).join(), /Unreachable gate/);
      assert.equal(runtime.valid(p), false);
    }
  }
});

test("steeper grades gain speed and mirrored bends cause opposite drift", () => {
  function coast(bend, elevation) {
    const p = challenge(starter()),
      l = p.levels[0];
    Object.assign(l, { assist: false, grip: 1 });
    Object.assign(l.points[1], { x: bend, y: elevation });
    const run = runtime.simulation(p);
    for (let tick = 0; tick < 65; tick++) run.step();
    return run.state;
  }
  const right = coast(12, 0),
    left = coast(-12, 0),
    flat = coast(0, 0);
  assert.ok(right.x < 0);
  assert.equal(right.x, -left.x);
  assert.ok(right.z < flat.z);
  assert.ok(coast(0, -12).z > flat.z);
});

test("raising a fork costs speed on its uphill ramp and leaves the lower route alone", () => {
  function travel(rise, side) {
    const p = starter();
    p.levels[1].fork.rise = rise;
    const run = runtime.simulation(p, {
      level: "divide",
      spawn: { x: 0, y: 69 },
    });
    const input = 8 | ((40 + 20 * side) << 4);
    for (let tick = 0; tick < 96; tick++) run.step(input);
    assert.equal(run.state.route, side);
    return run.state.z;
  }
  assert.ok(travel(8, -1) < travel(1, -1));
  assert.equal(travel(8, 1), travel(1, 1));
});
