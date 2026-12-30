import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const read = (path) => readFileSync(new URL('../../../' + path, import.meta.url), 'utf8');
const runtime = 'spa/ayrport/public/studio-kit/v1/';
const launch = read(runtime + 'launch.js');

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
      createElement: () => canvas,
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
