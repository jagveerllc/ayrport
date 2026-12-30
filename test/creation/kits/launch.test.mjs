import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const script = new URL('../../../spa/ayrport/public/studio-kit/v1/launch.js', import.meta.url);
const launch = readFileSync(script, 'utf8');

// Exercise the shipped listener with a host and a kit that records when play begins.
function gamelet(AudioContext = class {}) {
  const origin = 'https://host.example';
  const type = 'ayrport.gamelet.v1';
  const nonce = 'ticket';
  const demo = { challenge: { slug: 'round' } };
  const messages = [], calls = [];
  const parent = {
    postMessage(message, target) {
      assert.equal(target, origin);
      assert.equal(message.type, type);
      assert.equal(message.nonce, nonce);
      messages.push([message.event, { ...message.payload }]);
    },
  };
  let receive;
  runInNewContext(launch, {
    URL, URLSearchParams, parent, window: {}, AudioContext,
    location: { hash: `#ayrport_gamelet=round&ayrport_origin=${origin}&ayrport_nonce=${nonce}` },
    document: {
      querySelector: () => ({ remove() {}, focus() {} }),
      getElementById: () => ({ textContent: JSON.stringify({ demo }) }),
    },
    matchMedia: () => ({ matches: false }),
    addEventListener(event, listener) {
      if (event === 'message') receive = listener;
    },
    startKit(_canvas, _project, { paused, muted }) {
      calls.push(['mount', paused, muted]);
      return {
        pause: value => calls.push(['pause', value]),
        mute: value => calls.push(['mute', value]),
      };
    },
  });
  function send(event, payload = {}) {
    receive({ origin, source: parent, data: { type, nonce, event, payload } });
  }
  return { send, messages, calls };
}

test('Explore can finish preloading while the kit stays paused and muted', () => {
  const { send, messages, calls } = gamelet();
  send('initialize', { paused: true, muted: true, autoplay: true });
  send('initialize', { paused: false, muted: false });
  assert.deepEqual(calls, [['mount', true, true]]);
  assert.deepEqual(messages, [['ready', {}], ['audioState', { state: 'muted' }]]);

  // Handoff checks liveness with mute, even if the setting is unchanged.
  send('mute', { muted: true });
  send('resume');
  send('mute', { muted: false });
  send('pause');
  send('resume');
  assert.deepEqual(messages.slice(2), [
    ['audioState', { state: 'muted' }],
    ['started', {}],
    ['audioState', { state: 'blocked' }],
  ]);
  assert.deepEqual(calls.filter(([name]) => name === 'mute'), [['mute', true], ['mute', false]]);
});

test('an unmuted launch without Web Audio is silent and starts once', () => {
  const { send, messages } = gamelet(null);
  send('initialize', { paused: false, muted: false });
  send('resume');
  send('mute', { muted: true });
  assert.deepEqual(messages, [
    ['ready', {}],
    ['audioState', { state: 'silent' }],
    ['started', {}],
    ['audioState', { state: 'muted' }],
  ]);
});
