import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createHash } from "node:crypto";
import {
  challenge,
  starter,
  problems,
  arc,
} from "../../../spa/ayrport/src/app/features/game-designer/lantern.ts";
import runtime from "../../../spa/ayrport/public/studio-kit/v1/lantern.js";

const data = (name) =>
  JSON.parse(
    readFileSync(
      new URL("../../../sdk/lantern/" + name + ".json", import.meta.url),
      "utf8",
    ),
  );
const replay = data("winning-replay");
const changes = new Map(replay.changes);

test("the browser sprite sheet and the editable starter match the kit", () => {
  const js = readFileSync(
    new URL(
      "../../../spa/ayrport/public/studio-kit/v1/lantern.js",
      import.meta.url,
    ),
    "utf8",
  );
  const art = js.split("// ART START")[1].split("// ART END")[0];
  assert.equal(
    createHash("sha256").update(art).digest("hex"),
    starter().assets.art,
  );
  assert.deepEqual(starter(), data("starter"));
  assert.equal(replay.simulation, starter().simulation);
  assert.equal(replay.seed, starter().seed);
});

function play(timed) {
  const results = [],
    saves = [],
    checks = [];
  const p = timed ? challenge(starter()) : starter();
  const run = runtime.simulation(p, {
    challenge: timed,
    onFinish: (result) => results.push(result),
    onSave: (save) => saves.push(save),
    get progress() {
      assert.ok(!timed);
    },
  });
  let held = 0;
  for (let tick = 1; tick <= 520; tick++) {
    held = changes.get(tick) ?? held;
    run.step(held);
    const s = run.state;
    if (
      replay.checks.some((c) => c[0] === tick) &&
      (!timed || tick < replay.gamelet.ticks)
    ) {
      checks.push([
        s.tick,
        s.level,
        s.x,
        s.y,
        s.score,
        s.checkpoint.id,
        ...s.open.keys(),
      ]);
    }
  }
  const goal = timed ? replay.gamelet : replay.full;
  assert.deepEqual(results, [{ won: true, score: goal.score }]);
  assert.equal(run.state.tick, goal.ticks);
  assert.deepEqual(
    checks,
    replay.checks.filter((c) => !timed || c[0] < goal.ticks),
  );
  assert.equal(saves.length, timed ? 0 : 2);
  return { checks, saves };
}

test("the same tick-indexed input wins twice, both as a full game and a timed slice", () => {
  const first = play(false);
  assert.deepEqual(first, play(false));
  assert.deepEqual(play(true), play(true));
  const resume = runtime.simulation(starter(), {
    progress: first.saves.at(-1),
  });
  assert.equal(resume.state.room.id, "summit");
  assert.equal(resume.state.checkpoint.id, "checkpoint");
  assert.deepEqual([...resume.state.collected], ["flame-1", "flame-2"]);
});

test("checkpoints preserve only the remaining time on a collection gate", () => {
  const p = challenge(starter());
  const room = p.levels[0];
  room.tiles.fill("........#...........", 0, 8);
  room.tiles[8] = ".".repeat(20);
  room.entities = [
    { id: "start", kind: "spawn", x: 1, y: 8 },
    { id: "light", kind: "lantern", x: 2, y: 8 },
    { id: "flag", kind: "checkpoint", x: 4, y: 8 },
    { id: "gate", kind: "door", x: 8, y: 8 },
    { id: "end", kind: "exit", x: 11, y: 8 },
  ];
  room.rules = [
    { id: "open", trigger: "collect", count: 1, door: "gate", seconds: 10 },
  ];
  assert.deepEqual(problems(p), []);
  let progress;
  const run = runtime.simulation(p, { onSave: (save) => (progress = save) });
  for (let i = 0; i < 120; i++) run.step(2);
  assert.equal(run.state.status, "won");
  assert.deepEqual(progress.collected, ["light"]);
  const resume = runtime.simulation(p, { progress });
  for (let i = 0; i < 120; i++) resume.step(2);
  assert.equal(resume.state.status, "won");
  const waiting = runtime.simulation(p, { progress });
  const remaining = waiting.state.open.get("gate");
  assert.ok(remaining > 0 && remaining < 600);
  for (let i = 1; i < remaining; i++) waiting.step();
  assert.equal(waiting.state.open.size, 1);
  waiting.step();
  assert.equal(waiting.state.open.size, 0);
  assert.equal(waiting.state.collected.size, 0);

  // Old saves lacked timers. Invalid timers cannot hold a door open indefinitely.
  for (const timers of [undefined, [["gate", 601]], [["other", 20]]]) {
    const old = runtime.simulation(p, { progress: { ...progress, timers } });
    assert.equal(old.state.open.size, 0);
    assert.equal(old.state.collected.size, 0);
    for (let i = 0; i < 20; i++) old.step(1);
    for (let i = 0; i < 120; i++) old.step(2);
    assert.equal(old.state.status, "won");
  }
});

test("a closed gate blocks movement and a timed plate resets on the expiry tick", () => {
  const p = starter();
  const run = runtime.simulation(p);
  for (let i = 0; i < 300; i++) run.step(2);
  assert.equal(run.state.x, 14 * 96 - 28);
  assert.equal(run.state.status, "playing");
  p.levels[0].rules[0].seconds = 1;
  const plate = runtime.simulation(p, { spawn: { x: 2, y: 3 } });
  plate.step();
  assert.equal(plate.state.open.get("door"), 61);
  for (let i = 1; i < 61; i++) plate.step();
  assert.equal(plate.state.open.size, 0);
});

test("falling respawns at a checkpoint and three falls end the game", () => {
  const p = starter();
  const l = p.levels[0];
  l.tiles[9] = "############........";
  l.entities = l.entities.filter((e) => e.kind !== "platform");
  const run = runtime.simulation(p, { spawn: { x: 10, y: 8 } });
  for (let t = 0; t < 300; t++) run.step(2);
  assert.equal(run.state.checkpoint.id, "checkpoint");
  assert.equal(run.state.deaths, 3);
  assert.equal(run.state.status, "lost");
});

test("a platform carries the player and returns along its route", () => {
  const p = starter();
  const platform = p.levels[0].entities.find((e) => e.kind === "platform");
  platform.to = { x: 12, y: 7 };
  const run = runtime.simulation(p, { spawn: { x: 10, y: 6 } });
  for (let t = 0; t < 64; t++) run.step();
  assert.equal(run.state.platforms[0].x, 12 * 96);
  assert.equal(run.state.x, 12 * 96 + 48 - 3);
  for (let t = 0; t < 64; t++) run.step();
  assert.equal(run.state.platforms[0].x, 10 * 96);
  assert.equal(run.state.x, 10 * 96 + 48 - 3);
});

test("the preview arc agrees with unobstructed integer physics at each jump strength", () => {
  for (let jump = 8; jump <= 16; jump++) {
    const p = starter();
    p.jump = jump;
    p.levels[0].tiles.fill(".".repeat(20), 0, 9);
    const run = runtime.simulation(p);
    for (const point of arc(jump).slice(1)) {
      run.step(6);
      assert.deepEqual(
        { x: (run.state.x - 144) / 96, y: (run.state.y - 864) / 96 },
        point,
      );
    }
  }
});

test("both authoring and isolated players reject unbounded structures and unexpected instructions", () => {
  const invalid = [
    (p) => (p.levels.length = 9),
    (p) => (p.jump = 17),
    (p) => (p.seed = -1),
    (p) => (p.simulation = 2),
    (p) => (p.assets.art = "other"),
    (p) => (p.bindings.left = "KeyZ"),
    (p) => (p.script = "alert()"),
    (p) => (p.levels[0].tiles[5] = "x".repeat(20)),
    (p) => delete p.levels[0].tiles[5],
    (p) => (p.challenge.seconds = 4),
    (p) => (p.challenge.seconds = 121),
    (p) => (p.challenge.level = "bad"),
    (p) => (p.levels[0].entities.length = 41),
    (p) => (p.levels[0].rules.length = 17),
    (p) => (p.levels[0].entities[0].x = 20),
    (p) => (p.levels[0].entities[1].kind = "script"),
    (p) => (p.levels[0].entities[1].id = "door"),
    (p) => (p.levels[0].rules[0].action = "spawn"),
    (p) => (p.levels[0].rules[0].trigger = "tick"),
    (p) => (p.levels[0].rules[0].door = "missing"),
    (p) => (p.levels[0].rules[0].seconds = 61),
    (p) => (p.levels[1].rules[0].count = 4),
  ];
  for (const mutate of invalid) {
    const p = starter();
    mutate(p);
    assert.ok(problems(p).length, mutate.toString());
    assert.equal(runtime.valid(p), false, mutate.toString());
    assert.throws(() => runtime.simulation(p));
  }
  for (const spawn of [
    { x: 20, y: 9 },
    { x: 0, y: 9 },
    { x: 14, y: 8 },
  ]) {
    assert.throws(() => runtime.simulation(starter(), { spawn }));
  }
});

// Exercise the browser entry point under a controlled frame clock, including
// rapid pause/restart/dispose. Pixel rendering has separate browser checks.
test("a preloaded slice never reads progress, clears inputs on pause and completes once per attempt", () => {
  const pending = new Map();
  const canvas = new EventTarget();
  const drawing = new Proxy({}, { get: () => () => drawing });
  Object.assign(canvas, {
    getContext: () => drawing,
    setAttribute() {},
    style: {},
  });
  let id = 0,
    now = 0;
  globalThis.window = new EventTarget();
  globalThis.document = { createElement: () => canvas };
  globalThis.requestAnimationFrame = (fn) => {
    pending.set(++id, fn);
    return id;
  };
  globalThis.cancelAnimationFrame = (id) => pending.delete(id);
  const advance = (frames) => {
    for (let i = 0; i < frames; i++) {
      const callbacks = [...pending.values()];
      pending.clear();
      now += 100;
      callbacks.forEach((fn) => fn(now));
    }
  };
  const results = [];
  const p = starter();
  p.challenge.seconds = 5;
  const kit = globalThis.startKit(canvas, p, {
    challenge: true,
    paused: true,
    get progress() {
      assert.fail("read progress");
    },
    get onSave() {
      assert.fail("accessed writes");
    },
    onFinish: (result) => results.push(result),
  });
  assert.equal(pending.size, 0);
  kit.pause(false);
  window.dispatchEvent(
    Object.assign(new Event("keydown"), { code: "ArrowRight" }),
  );
  kit.pause(true);
  advance(100);
  assert.equal(results.length, 0);
  for (let i = 0; i < 20; i++) {
    kit.mute(i % 2 === 0);
    kit.restart();
    kit.pause(false);
    assert.equal(pending.size, 1);
    advance(50);
    assert.equal(results.length, i);
    advance(20);
    assert.deepEqual(results.at(-1), { won: false, score: 0 });
    assert.equal(results.length, i + 1);
    assert.equal(pending.size, 0);
  }
  kit.restart();
  kit.dispose();
  kit.dispose();
  kit.pause(false);
  kit.restart();
  advance(100);
  assert.equal(pending.size, 0);
  assert.equal(results.length, 20);
});

test("the API, editor and runtime share project validation fixtures", () => {
  const cases = new URL("../../fixtures/lantern-invalid.json", import.meta.url);
  for (const { at, value } of JSON.parse(readFileSync(cases, "utf8"))) {
    const project = starter();
    const path = at.split(".");
    const field = path.pop();
    const target = path.reduce((parent, k) => parent[k], project);
    target[field] = value;
    assert.ok(problems(project).length, at);
    assert.equal(runtime.valid(project), false, at);
  }
});
