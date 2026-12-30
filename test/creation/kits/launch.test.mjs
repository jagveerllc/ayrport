import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const read = (path) => readFileSync(new URL('../../../' + path, import.meta.url), 'utf8');
const runtime = 'spa/ayrport/public/studio-kit/v1/';
const launch = read(runtime + 'launch.js');

// Drive checkpoint callbacks separately from the simulations and observe the SDK calls.
async function fullGame(project, capabilities, saves) {
  const controls = { canvas: { focus() {} }, nav: {}, output: {}, '#challenge': {} };
  let script, current;
  runInNewContext(launch, {
    URLSearchParams, structuredClone, crypto, self: {}, parent: {},
    location: { hash: '#ayrport_nonce=ticket&ayrport_origin=https://host.example' },
    document: {
      createElement: () => ({}),
      head: { append(value) { script = value; } },
      querySelector: (name) => controls[name] ??= {},
      getElementById: () => ({ textContent: JSON.stringify({ project, demo: project }) }),
    },
    addEventListener() {},
    matchMedia: () => ({ matches: false }),
    Ayrport: { capabilities: async () => capabilities, saves, game: { ready() {} } },
    startKit(canvas, game, options) {
      current = options;
      return { dispose() {} };
    },
  });
  await script.onload();
  return {
    get play() { return current; },
    toggle: () => controls['#challenge'].onclick(),
    status: controls.output,
  };
}

for (const [kit, mode, capabilities] of [
  ['lantern', 'guest', { canSave: false, canAutosaveLocally: true }],
  ['ember', 'cloud', { canSave: true }],
]) {
  test(kit + ' ' + mode + ' checkpoints resume on reload and stay out of challenges', async () => {
    const project = JSON.parse(read('sdk/' + kit + '/starter.json'));
    const [start, checkpoint] = project.levels.map(({ id }) => ({ level: id, schema: project.progression }));
    const loads = [], writes = [];
    let saved = null;
    const saves = {
      async load({ slot }) {
        loads.push(slot);
        return saved;
      },
      async save({ slot, expectedRevision, data }) {
        writes.push([slot, expectedRevision, data.level]);
        saved = { data, revision: 'rev' + writes.length };
        return { slot, revision: saved.revision };
      },
    };
    const first = await fullGame(project, capabilities, saves);
    assert.equal(first.play.progress, undefined);
    first.play.onSave(start);
    first.play.onSave(checkpoint);
    await new Promise(setImmediate);
    const next = await fullGame(project, capabilities, saves);
    assert.deepEqual(next.play.progress, checkpoint);
    next.toggle();
    assert.equal(next.play.progress, undefined);
    next.play.onSave({ level: 'practice' });
    next.toggle();
    assert.deepEqual(next.play.progress, checkpoint);
    next.play.onSave(start);
    await new Promise(setImmediate);
    assert.deepEqual(loads, ['autosave', 'autosave']);
    assert.deepEqual(writes, [
      ['autosave', null, start.level],
      ['autosave', 'rev1', checkpoint.level],
      ['autosave', 'rev2', start.level],
    ]);
  });
}

test('a failed load allows play without overwriting an unseen checkpoint', async () => {
  const calls = [];
  const project = JSON.parse(read('sdk/ember/starter.json'));
  const game = await fullGame(project, { canAutosaveLocally: true }, {
    async load({ slot }) {
      calls.push(slot);
      throw Error('Storage unavailable');
    },
    async save() { calls.push('write'); },
  });
  assert.equal(game.play.progress, undefined);
  game.play.onSave({ level: project.levels[0].id });
  await new Promise(setImmediate);
  assert.deepEqual(calls, ['autosave']);
  assert.match(game.status.textContent, /session/);
});

// Run both shipped scripts. Keep the clock still and drive Web Audio state changes by hand.
function gamelet(kit, AudioContext) {
  const origin = 'https://host.example';
  const type = 'ayrport.gamelet.v1';
  const nonce = 'ticket';
  const demo = JSON.parse(read('sdk/' + kit + '/starter.json'));
  const messages = [];
  const parent = {
    postMessage(message, target) {
      assert.equal(target, origin);
      assert.equal(message.type, type);
      assert.equal(message.nonce, nonce);
      messages.push([message.event, { ...message.payload }]);
    },
  };
  const window = new EventTarget();
  const canvas = new EventTarget();
  const drawing = new Proxy({ canvas }, { get: (obj, key) => obj[key] ?? (() => drawing) });
  Object.assign(canvas, {
    getContext: (kind) => kind === '2d' ? drawing : null,
    style: {},
    setAttribute() {},
    focus() {},
  });
  const frames = new Set();
  let receive;
  const hash = new URLSearchParams({
    ayrport_gamelet: demo.challenge.slug, ayrport_origin: origin, ayrport_nonce: nonce,
  });
  runInNewContext(read(runtime + kit + '.js') + '\n' + launch, {
    URL, URLSearchParams, parent, window, AbortController, AudioContext,
    location: { hash: '#' + hash },
    document: {
      createElement(tag) {
        assert.notEqual(tag, 'script', 'gamelets must never load the full game SDK');
        return canvas;
      },
      querySelector: (name) => name === 'canvas' ? canvas : { remove() {} },
      getElementById: () => ({ textContent: JSON.stringify({ demo }) }),
    },
    matchMedia: () => ({ matches: false }),
    requestAnimationFrame(fn) {
      frames.add(fn);
      return fn;
    },
    cancelAnimationFrame: (fn) => frames.delete(fn),
    addEventListener(event, listener) {
      if (event === 'message') receive = listener;
    },
    removeEventListener() {},
  });
  function send(event, payload = {}) {
    receive({ origin, source: parent, data: { type, nonce, event, payload } });
  }
  const press = () => window.dispatchEvent(Object.assign(new Event('keydown'), { code: 'ArrowRight' }));
  const states = () => messages.filter(([event]) => event === 'audioState').map(([, data]) => data.state);
  return { send, messages, frames, press, states };
}

for (const kit of ['lantern', 'ember']) {
  test(kit + ' preloads paused, acknowledges repeated mute and starts once', () => {
    const { send, messages, frames } = gamelet(kit, class {});
    send('initialize', { paused: true, muted: true, autoplay: true });
    send('initialize', { paused: false, muted: false });
    assert.equal(frames.size, 0);
    assert.deepEqual(messages, [['ready', {}], ['audioState', { state: 'muted' }]]);

    // Handoff checks liveness with mute, even if the setting is unchanged.
    send('mute', { muted: true });
    send('resume');
    send('mute', { muted: false });
    send('pause');
    send('resume');
    assert.equal(frames.size, 1);
    assert.deepEqual(messages.slice(2), [
      ['audioState', { state: 'muted' }],
      ['started', {}],
      ['audioState', { state: 'blocked' }],
    ]);
  });

  test(kit + ' follows audio output through input, interruption, mute and disposal', () => {
    const contexts = [];
    class AudioContext {
      state = 'suspended';
      constructor() { contexts.push(this); }
      async resume() {}
      async close() { this.state = 'closed'; }
      change(state) {
        this.state = state;
        this.onstatechange?.();
      }
    }
    const { send, press, states } = gamelet(kit, AudioContext);
    send('initialize', { paused: false, muted: false });
    assert.equal(contexts.length, 0);
    press();
    const [first] = contexts;
    assert.deepEqual(states(), ['blocked']);
    first.change('running');
    first.change('running');
    first.change('interrupted');
    first.change('running');
    send('mute', { muted: true });
    assert.equal(first.state, 'closed');
    assert.equal(first.onstatechange, null);
    press();
    assert.equal(contexts.length, 1);
    send('mute', { muted: false });
    press();
    const second = contexts[1];
    const pending = second.onstatechange;
    send('dispose');
    assert.equal(second.state, 'closed');
    assert.equal(second.onstatechange, null);
    pending();
    assert.deepEqual(states(), ['blocked', 'playing', 'blocked', 'playing', 'muted', 'blocked']);
  });

  test(kit + ' reports silent when Web Audio is absent or cannot open', () => {
    const unsupported = gamelet(kit);
    unsupported.send('initialize', { muted: false });
    unsupported.send('resume');
    assert.deepEqual(unsupported.messages.map(([event]) => event), ['ready', 'audioState', 'started']);
    assert.deepEqual(unsupported.states(), ['silent']);

    const unavailable = gamelet(kit, class {
      constructor() { throw new Error('No output'); }
    });
    unavailable.send('initialize', { muted: false });
    unavailable.press();
    assert.deepEqual(unavailable.states(), ['blocked', 'silent']);
  });
}
