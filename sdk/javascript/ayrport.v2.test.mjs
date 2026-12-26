import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';

const script = readFileSync(new URL('./ayrport.v2.js', import.meta.url), 'utf8');
const APP = 'http://app.lvh.me:4201';
const NONCE = '1234567890abcdef1234567890abcdef';

/** A fake clock: timers run only when the test advances it. */
function clock() {
  let now = 0;
  let next = 0;
  const timers = new Map();
  return {
    setTimeout: (callback, delay) => { timers.set(++next, { at: now + delay, callback }); return next; },
    clearTimeout: (id) => timers.delete(id),
    get pending() { return timers.size; },
    advance(ms) {
      now += ms;
      for (const [id, timer] of [...timers].sort((a, b) => a[1].at - b[1].at)) {
        if (timer.at > now || !timers.has(id)) continue;
        timers.delete(id);
        timer.callback();
      }
    },
  };
}

/**
 * A Storage class of its own (the SDK hooks its prototype) and its localStorage. `poke` writes past setItem, as
 * `localStorage.key = value` does in a browser.
 */
function storageOf(seed = {}) {
  class Storage {
    #items = new Map();
    get length() { return this.#items.size; }
    key(index) { return [...this.#items.keys()][index] ?? null; }
    getItem(key) { return this.#items.has(String(key)) ? this.#items.get(String(key)) : null; }
    setItem(key, value) {
      if (String(value).length > 5_000_000) throw new Error('QuotaExceededError');
      this.#items.set(String(key), String(value));
    }
    removeItem(key) { this.#items.delete(String(key)); }
    clear() { this.#items.clear(); }
    poke(key, value) { this.#items.set(key, value); }
    entries() { return Object.fromEntries(this.#items); }
  }
  const localStorage = new Storage();
  for (const [key, value] of Object.entries(seed)) localStorage.setItem(key, value);
  return { Storage, localStorage, originals: { ...Object.getOwnPropertyDescriptors(Storage.prototype) } };
}

/**
 * Runs the SDK in a fresh context, as a frame of the app at APP (from session storage, as after the delivery
 * bootstrap). `hash` puts the routing values in the fragment instead; `standalone` makes the frame its own parent.
 */
function frame({ hash = '', storage = { origin: APP, nonce: NONCE }, standalone = false, timers = clock(),
  local = storageOf() } = {}) {
  const sent = [];
  const listeners = new Map();
  const documentListeners = new Map();
  const errors = [];
  const warnings = [];
  const document = {
    visibilityState: 'visible',
    addEventListener: (name, callback) => documentListeners.set(name, callback),
    removeEventListener: (name, callback) => {
      if (documentListeners.get(name) === callback) documentListeners.delete(name);
    },
  };
  const parent = { postMessage: (data, origin) => sent.push({ data, origin }) };
  const window = {
    location: { hash, origin: 'https://game.example.test' },
    sessionStorage: {
      getItem: (key) => {
        if (storage === 'blocked') throw new Error('SecurityError');
        return key.endsWith('origin') ? storage.origin : storage.nonce;
      },
    },
    setTimeout: timers.setTimeout,
    clearTimeout: timers.clearTimeout,
    addEventListener: (name, callback) => listeners.set(name, callback),
    removeEventListener: (name, callback) => { if (listeners.get(name) === callback) listeners.delete(name); },
    console: { error: (...args) => errors.push(args), warn: (...args) => warnings.push(args) },
    Storage: local.Storage,
    localStorage: local.localStorage,
    document,
  };
  window.parent = standalone ? window : parent;
  vm.runInNewContext(script, { window, URL, URLSearchParams, TextEncoder });
  const deliver = (data, origin = APP, source = parent) => listeners.get('message')({ source, origin, data });
  const reply = (body, origin, source) => deliver({ protocol: 'ayrport.bridge', version: 2, nonce: NONCE, ...body },
    origin, source);
  const answer = (index, result) => reply({ type: 'response', id: sent[index].data.id, ok: true, result });
  const fail = (index, code) => reply({ type: 'response', id: sent[index].data.id, ok: false,
    error: { code, message: code } });
  const fire = (name) => listeners.get(name)?.();
  const hide = () => { document.visibilityState = 'hidden'; documentListeners.get('visibilitychange')?.(); };
  return { sdk: window.Ayrport, sent, reply, deliver, answer, fail, fire, hide, parent, errors, warnings, timers,
    local, listeners };
}

/** Lets settled promises run their handlers. */
const settle = () => new Promise((resolve) => setImmediate(resolve));

test('score requests target only their parent, and spoofed replies cannot resolve them', async () => {
  const f = frame(); let resolved = false;
  const promise = f.sdk.scores.submit({ board: 'main', score: 20 }).then(value => { resolved = true; return value; });
  const id = f.sent[0].data.id;
  assert.equal(f.sent[0].origin, APP);
  assert.equal(f.sent[0].data.method, 'submitScore');
  assert.equal(f.sent[0].data.payload.gameId, undefined);
  const response = { type: 'response', id, ok: true, result: { score: 20 } };
  f.reply(response, 'https://evil.example'); f.reply(response, APP, {});
  f.reply({ ...response, nonce: 'bad' }); await Promise.resolve(); assert.equal(resolved, false);
  f.reply(response); assert.equal((await promise).score, 20);
});

test('every operation sends its own method with the payload it was given', () => {
  const f = frame();
  const roomId = '00000000-0000-4000-8000-000000000001';
  const calls = [
    [() => f.sdk.capabilities(), 'capabilities', {}],
    [() => f.sdk.player(), 'getPlayer', {}],
    [() => f.sdk.saves.load({ slot: 'main' }), 'loadSave', { slot: 'main' }],
    [() => f.sdk.saves.save({ slot: 'main', data: { a: 1 }, expectedRevision: null }), 'save',
      { slot: 'main', data: { a: 1 }, expectedRevision: null }],
    [() => f.sdk.saves.list(), 'listSlots', {}],
    [() => f.sdk.saves.delete({ slot: 'main', expectedRevision: '"r"' }), 'deleteSave',
      { slot: 'main', expectedRevision: '"r"' }],
    [() => f.sdk.preferences.load(), 'loadPreferences', {}],
    [() => f.sdk.scores.mine({ board: 'b' }), 'myScore', { board: 'b' }],
    [() => f.sdk.scores.leaderboard({ board: 'b' }), 'leaderboard', { board: 'b' }],
    [() => f.sdk.achievements.unlock('first_win'), 'unlockAchievement', { achievement: 'first_win' }],
    [() => f.sdk.achievements.list(), 'listAchievements', {}],
    [() => f.sdk.multiplayer.create(), 'createRoom', {}],
    [() => f.sdk.multiplayer.join({ roomId }), 'joinRoom', { roomId }],
    [() => f.sdk.multiplayer.read({ roomId, after: 3 }), 'readRoom', { roomId, after: 3 }],
    [() => f.sdk.multiplayer.send({ roomId, requestId: 'r1', data: { x: 1 } }), 'sendMessage',
      { roomId, requestId: 'r1', data: { x: 1 } }],
    [() => f.sdk.multiplayer.leave({ roomId }), 'leaveRoom', { roomId }],
    [() => f.sdk.multiplayer.invitation(), 'getInvitation', {}],
    [() => f.sdk.multiplayer.invite({ roomId }), 'inviteToRoom', { roomId }],
    [() => f.sdk.multiplayer.connect({ roomId }), 'realtimeConnect', { roomId }],
    [() => f.sdk.multiplayer.broadcast({ x: 2 }), 'realtimeSend', { data: { x: 2 } }],
    [() => f.sdk.multiplayer.disconnect(), 'realtimeDisconnect', {}],
  ];
  for (const [call, method, payload] of calls) {
    void call().catch(() => {});
    const message = f.sent.at(-1).data;
    assert.equal(message.method, method);
    assert.deepEqual(JSON.parse(JSON.stringify(message.payload)), payload);
    assert.equal(message.protocol, 'ayrport.bridge');
    assert.equal(message.version, 2);
    assert.equal(message.type, 'request');
    assert.equal(message.nonce, NONCE);
  }
  assert.equal(new Set(f.sent.map((s) => s.data.id)).size, calls.length, 'request IDs are unique');
});

test('room events require the parent identity and can be unsubscribed', () => {
  const f = frame(); const events = [];
  const off = f.sdk.multiplayer.onMessage(data => events.push(data));
  f.reply({ type: 'event', event: 'multiplayer.message', data: { x: 1 } }, 'https://evil.example');
  assert.equal(events.length, 0);
  f.reply({ type: 'event', event: 'multiplayer.message', data: { x: 2 } });
  assert.equal(events[0].x, 2); off();
  f.reply({ type: 'event', event: 'multiplayer.message', data: { x: 3 } }); assert.equal(events.length, 1);
});

test('events reach only their own handlers, and one failing handler does not stop the others', () => {
  const f = frame();
  const messages = []; const disconnects = [];
  f.sdk.multiplayer.onMessage(() => { throw new Error('game bug'); });
  f.sdk.multiplayer.onMessage((data) => messages.push(data));
  f.sdk.multiplayer.onDisconnect((data) => disconnects.push(data));
  f.reply({ type: 'event', event: 'multiplayer.disconnected', data: { roomId: 'r' } });
  f.reply({ type: 'event', event: 'multiplayer.message', data: { x: 1 } });
  f.reply({ type: 'event', event: 'something.else', data: { x: 2 } });
  assert.deepEqual(messages.map((m) => m.x), [1]);
  assert.deepEqual(disconnects.map((d) => d.roomId), ['r']);
  assert.equal(f.errors.length, 1, 'the failing handler is reported on the console');
  assert.throws(() => f.sdk.multiplayer.onMessage('not a function'), { name: 'TypeError' });
});

test('events need the protocol, version 2 and the launch nonce', () => {
  const f = frame(); const events = [];
  f.sdk.multiplayer.onMessage((data) => events.push(data));
  const event = { type: 'event', event: 'multiplayer.message', data: { x: 1 } };
  f.deliver({ protocol: 'ayrport.bridge', version: 1, nonce: NONCE, ...event });
  f.deliver({ protocol: 'other', version: 2, nonce: NONCE, ...event });
  f.deliver({ protocol: 'ayrport.bridge', version: 2, ...event });
  f.deliver('{"protocol":"ayrport.bridge"}');
  f.deliver(null);
  assert.equal(events.length, 0);
  f.reply({ ...event, data: { x: 'y'.repeat(1_300_000) } });
  assert.equal(events.length, 0, 'oversized messages are dropped');
});

test('server errors and session invalidation reject promises and clear pending work', async () => {
  const f = frame(); const failed = f.sdk.multiplayer.join({ roomId: 'missing' });
  f.reply({ type: 'response', id: f.sent[0].data.id, ok: false, error: { code: 'room-not-found', message: 'Room unavailable.' } });
  await assert.rejects(failed, { code: 'room-not-found' });
  const pending = f.sdk.saves.list(); f.reply({ type: 'invalidate' });
  await assert.rejects(pending, { code: 'session-ended' });
  await assert.rejects(f.sdk.player(), { code: 'unavailable' });
});

test('invalidation ends every pending call and handler, and only the host can send it', async () => {
  const timers = clock();
  const f = frame({ timers }); const events = [];
  f.sdk.multiplayer.onMessage((data) => events.push(data));
  const calls = [f.sdk.saves.list(), f.sdk.capabilities(), f.sdk.scores.mine({ board: 'b' })];
  f.reply({ type: 'invalidate' }, 'https://evil.example');
  f.reply({ type: 'invalidate' }, APP, {});
  f.reply({ type: 'invalidate', nonce: 'x'.repeat(32) });
  f.reply({ type: 'event', event: 'multiplayer.message', data: { x: 1 } });
  assert.equal(events.length, 1, 'forged invalidations change nothing');
  f.reply({ type: 'invalidate' });
  for (const call of calls) await assert.rejects(call, { code: 'session-ended' });
  assert.equal(timers.pending, 0, 'their timeouts are cleared');
  f.reply({ type: 'event', event: 'multiplayer.message', data: { x: 2 } });
  assert.equal(events.length, 1, 'handlers are dropped');
  // A late answer to an ended call is ignored, and the SDK can't be pointed elsewhere by the game afterwards.
  f.reply({ type: 'response', id: f.sent[0].data.id, ok: true, result: [] });
  await assert.rejects(f.sdk.saves.list(), { code: 'unavailable' });
  assert.equal(f.sent.length, 3);
});

test('a call without an answer times out after 15 seconds, and a late answer is ignored', async () => {
  const timers = clock();
  const f = frame({ timers });
  let outcome;
  f.sdk.saves.load({ slot: 'main' }).then(() => { outcome = 'resolved'; }, (error) => { outcome = error.code; });
  timers.advance(14_999); await settle();
  assert.equal(outcome, undefined);
  timers.advance(1); await settle();
  assert.equal(outcome, 'timeout');
  f.answer(0, null); await settle();
  assert.equal(outcome, 'timeout');
  // An answer in time clears its timer.
  const answered = f.sdk.saves.list();
  f.answer(1, []);
  assert.deepEqual([...await answered], []);
  assert.equal(timers.pending, 0);
});

test('at most 32 calls are pending; the next is refused as busy until one finishes', async () => {
  const f = frame();
  const calls = Array.from({ length: 32 }, () => f.sdk.capabilities());
  await assert.rejects(f.sdk.player(), { code: 'busy' });
  assert.equal(f.sent.length, 32, 'the refused call is never sent');
  f.answer(0, { canSave: false });
  assert.equal((await calls[0]).canSave, false);
  const next = f.sdk.player();
  assert.equal(f.sent.length, 33);
  f.answer(32, { playerId: 'p' });
  assert.equal((await next).playerId, 'p');
  // A failed answer frees its place too.
  f.reply({ type: 'response', id: f.sent[1].data.id, ok: false, error: { code: 'unavailable', message: 'x' } });
  await assert.rejects(calls[1], { code: 'unavailable' });
  void f.sdk.player().catch(() => {});
  assert.equal(f.sent.length, 34);
});

test('responses must be well formed, and an error without a code is reported as unavailable', async () => {
  const f = frame();
  let settled = false;
  const call = f.sdk.player().finally(() => { settled = true; });
  const id = f.sent[0].data.id;
  f.reply({ type: 'response', id, ok: 'yes', result: {} });
  f.reply({ type: 'answer', id, ok: true, result: {} });
  f.reply({ type: 'response', id: 'v2_999', ok: true, result: {} });
  await settle();
  assert.equal(settled, false);
  f.reply({ type: 'response', id, ok: false });
  await assert.rejects(call, (error) => error.code === 'unavailable' && typeof error.message === 'string');
});

test('payloads must be bounded JSON objects', async () => {
  const f = frame();
  const cyclic = {}; cyclic.self = cyclic;
  await assert.rejects(f.sdk.saves.load(null), { code: 'invalid-request' });
  await assert.rejects(f.sdk.saves.load([]), { code: 'invalid-request' });
  await assert.rejects(f.sdk.saves.save({ slot: 'a', data: cyclic, expectedRevision: null }), { code: 'invalid-request' });
  await assert.rejects(f.sdk.saves.save({ slot: 'a', data: 'x'.repeat(1_100_001), expectedRevision: null }),
    { code: 'too-large' });
  await assert.rejects(f.sdk.multiplayer.broadcast(1n), { code: 'invalid-request' });
  assert.equal(f.sent.length, 0);
  // The payload sent is a JSON copy: functions and undefined values never reach the host.
  void f.sdk.saves.save({ slot: 'a', data: { f() {}, u: undefined, n: 1 }, expectedRevision: null });
  assert.equal(JSON.stringify(f.sent[0].data.payload.data), '{"n":1}');
});

test('outside Ayrport every call fails as unavailable and nothing is sent', async () => {
  for (const options of [{ standalone: true }, { storage: { origin: null, nonce: null } }, { storage: 'blocked' }]) {
    const f = frame(options);
    await assert.rejects(f.sdk.capabilities(), { code: 'unavailable' });
    await assert.rejects(f.sdk.preferences.update({ patch: { a: 1 } }), { code: 'unavailable' });
    assert.equal(f.sent.length, 0);
    if (options.standalone) assert.equal(f.sdk.configure('https://app.example.com', NONCE), false);
  }
});

test('the fragment configures the SDK before session storage does', () => {
  const hash = `#ayrport_origin=${encodeURIComponent('https://app.example.com')}&ayrport_nonce=${'n'.repeat(20)}`;
  const f = frame({ hash });
  void f.sdk.player();
  assert.equal(f.sent[0].origin, 'https://app.example.com');
  assert.equal(f.sent[0].data.nonce, 'n'.repeat(20));
});

test('plain HTTP is restricted to explicit loopback development hosts', () => {
  const f = frame(); // configured once; a hostile game cannot switch the destination later.
  assert.equal(f.sdk.configure('https://other.example', '1234567890abcdef'), false);
});

test('configuration needs an exact HTTPS origin (or a loopback one) and a well-formed nonce', () => {
  const accepted = ['https://app.example.com', 'http://localhost:4200', 'http://127.0.0.1:8080', 'http://[::1]:4200',
    'http://app.ayrport.localhost:8080', 'http://lvh.me', 'http://app.lvh.me:4201'];
  const refused = ['http://app.example.com', 'https://app.example.com/', 'https://app.example.com/path',
    'ftp://app.example.com', 'http://localhost.example.com', 'http://lvh.me.example.com', 'not a url', ''];
  for (const origin of accepted)
    assert.equal(frame({ storage: { origin: null, nonce: null } }).sdk.configure(origin, NONCE), true, origin);
  for (const origin of refused)
    assert.equal(frame({ storage: { origin: null, nonce: null } }).sdk.configure(origin, NONCE), false, origin);
  for (const nonce of ['short', 'x'.repeat(129), 'has spaces in it here', 'contains/slash1234', undefined])
    assert.equal(frame({ storage: { origin: null, nonce: null } }).sdk.configure('https://a.example', nonce), false);
});

test('the SDK object is frozen', () => {
  const f = frame();
  assert.equal(Object.isFrozen(f.sdk), true);
  assert.equal(Object.isFrozen(f.sdk.saves), true);
  assert.equal(Object.isFrozen(f.sdk.multiplayer), true);
  assert.equal(f.sdk.version, 2);
});

test('preferences use dedicated operations and retain patches and revision responses', async () => {
  const f = frame();
  const load = f.sdk.preferences.load();
  assert.equal(f.sent[0].data.method, 'loadPreferences');
  f.reply({ type: 'response', id: f.sent[0].data.id, ok: true,
    result: { data: {}, revision: 0, updatedAt: null } });
  assert.equal((await load).revision, 0);
  const patch = { musicVolume: 0.4, muted: false, brightness: null };
  const update = f.sdk.preferences.update({ patch });
  assert.equal(f.sent[1].data.method, 'updatePreferences');
  assert.equal(JSON.stringify(f.sent[1].data.payload), JSON.stringify({ patch }));
  f.reply({ type: 'response', id: f.sent[1].data.id, ok: true,
    result: { data: { musicVolume: 0.4, muted: false }, revision: 7, updatedAt: '2026-11-06T00:00:00Z' } });
  assert.equal((await update).revision, 7);
  const denied = f.sdk.preferences.load();
  f.reply({ type: 'response', id: f.sent[2].data.id, ok: false,
    error: { code: 'sign-in-required', message: 'Sign in to use game services.' } });
  await assert.rejects(denied, { code: 'sign-in-required' });
});

test('invalid preference values are rejected before JSON can turn them into reset operations', async () => {
  const f = frame();
  for (const patch of [{ musicVolume: Infinity }, { musicVolume: NaN }, { musicVolume: undefined },
    { audio: {} }, { label: 'x'.repeat(129) }, { constructor: false }, []])
    await assert.rejects(f.sdk.preferences.update({ patch }), { code: 'invalid-preferences' });
  assert.equal(f.sent.length, 0);
});

test('preference patches are checked for keys, size and shape before they are sent', async () => {
  const f = frame();
  const tooMany = Object.fromEntries(Array.from({ length: 33 }, (_, i) => [`k${i}`, i]));
  const tooLarge = Object.fromEntries(Array.from({ length: 32 }, (_, i) => [`key${i}`, 'é'.repeat(70)]));
  const invalid = [
    undefined, null, {}, { patch: null }, { patch: 'x' }, { patch: { a: 1 }, extra: true },
    { patch: tooMany }, { patch: tooLarge },
    { patch: { '1st': 1 } }, { patch: { '': 1 } }, { patch: { ['k'.repeat(33)]: 1 } }, { patch: { 'a b': 1 } },
    { patch: { 'a.b': 1 } }, { patch: { prototype: 1 } }, { patch: { list: [1] } }, { patch: { big: 10n } },
  ];
  for (const options of invalid)
    await assert.rejects(f.sdk.preferences.update(options), { code: 'invalid-preferences' });
  assert.equal(f.sent.length, 0);
  // The limits themselves are allowed: 32 keys of 32 characters, 128-character strings, 4 KiB.
  const largest = Object.fromEntries(Array.from({ length: 32 }, (_, i) => [`k${String(i).padStart(31, '0')}`, 1]));
  for (const patch of [largest, { label: 'x'.repeat(128) }, { 'Key_with-dash': true, n: -0.5, empty: '' }]) {
    void f.sdk.preferences.update({ patch });
    assert.deepEqual(JSON.parse(JSON.stringify(f.sent.at(-1).data.payload.patch)), patch);
  }
});

test('loading progress goes to the host in whole percents, only upwards, and stops at ready', () => {
  const f = frame();
  const progress = () => f.sent.filter((s) => s.data.event === 'loading').map((s) => s.data.progress);
  assert.equal(f.sdk.game.loadingProgress(0), true);
  assert.equal(f.sdk.game.loadingProgress(0.004), false, 'the same percent again');
  assert.equal(f.sdk.game.loadingProgress(0.257), true);
  assert.equal(f.sdk.game.loadingProgress(0.1), false, 'never backwards');
  assert.equal(f.sdk.game.loadingProgress(7), true, 'clamped to 1');
  assert.deepEqual(progress(), [0, 0.25, 1]);
  for (const message of f.sent) {
    assert.equal(message.origin, APP);
    assert.equal(message.data.protocol, 'ayrport.bridge');
    assert.equal(message.data.version, 2);
    assert.equal(message.data.type, 'lifecycle');
    assert.equal(message.data.nonce, NONCE);
    assert.deepEqual(Object.keys(message.data).sort(), ['event', 'nonce', 'progress', 'protocol', 'type', 'version']);
  }
  assert.equal(f.sdk.game.ready(), true);
  assert.deepEqual(Object.keys(f.sent.at(-1).data).sort(), ['event', 'nonce', 'protocol', 'type', 'version']);
  assert.equal(f.sent.at(-1).data.event, 'ready');
  assert.equal(f.sdk.game.ready(), false, 'only the first ready counts');
  assert.equal(f.sdk.game.loadingProgress(1), false);
  assert.equal(f.sent.length, 4);
});

test('loading progress must be a finite number', () => {
  const f = frame();
  for (const value of [NaN, Infinity, '0.5', null, undefined, 1n])
    assert.throws(() => f.sdk.game.loadingProgress(value), { name: 'TypeError' });
  assert.equal(f.sdk.game.loadingProgress(-3), true, 'clamped to 0');
  assert.equal(f.sent[0].data.progress, 0);
});

test('a failing script is reported once by its kind and place, never by its text', () => {
  const f = frame();
  const GAME = 'https://game.example.test';
  const fail = (event) => f.listeners.get('error')(event);
  const reject = (reason) => f.listeners.get('unhandledrejection')({ reason });
  const named = (name, stack) => ({ name, message: 'the password is hunter2', stack });
  fail({ error: named('TypeError'), message: 'the password is hunter2', filename: `${GAME}/js/my%20game.js?v=1`, lineno: 12, colno: 4 });
  fail({ error: named('TypeError'), filename: `${GAME}/js/my%20game.js`, lineno: 12, colno: 4 });
  fail({ error: null, filename: `${GAME}/`, lineno: 3, colno: 0 });
  reject(named('RangeError', `RangeError: the password\n    at move (${GAME}/js/game.js:7:21)\n    at ${GAME}/index.html:1:1`));
  reject(named('Error', `move@${GAME}/js/other.js:9:2\n@${GAME}/index.html:1:1`));
  // Nothing to say about these: a script from elsewhere, a value that isn't an error, and an error without a place.
  fail({ error: named('TypeError'), filename: 'https://elsewhere.example/x.js', lineno: 1, colno: 1 });
  reject('no'); reject(undefined); reject(named('Error', 'Error: the password'));
  fail({ error: named('Error'), filename: '', lineno: 0, colno: 0 });
  const place = ({ errorType, file, line, column }) => [errorType, file, line, column];
  assert.deepEqual(f.sent.map((s) => place(s.data)), [['TypeError', 'js/my game.js', 12, 4], ['Error', 'index.html', 3, 0],
    ['RangeError', 'js/game.js', 7, 21], ['Error', 'js/other.js', 9, 2]]);
  assert.ok(f.sent.every((s) => s.origin === APP && s.data.type === 'lifecycle' && s.data.event === 'error'));
  assert.ok(!JSON.stringify(f.sent).includes('password'));
  for (let line = 100; line < 120; line++) fail({ error: named('Error'), filename: `${GAME}/a.js`, lineno: line, colno: 1 });
  assert.equal(f.sent.length, 10, 'ten different ones');
});

test('lifecycle signals do nothing outside Ayrport or after the session ended', () => {
  const standalone = frame({ standalone: true });
  assert.equal(standalone.sdk.game.loadingProgress(0.5), false);
  assert.equal(standalone.sdk.game.ready(), false);
  assert.equal(standalone.sent.length, 0);
  const ended = frame();
  ended.reply({ type: 'invalidate' });
  assert.equal(ended.sdk.game.loadingProgress(0.5), false);
  assert.equal(ended.sdk.game.ready(), false);
  assert.equal(ended.sent.length, 0);
  assert.equal(Object.isFrozen(ended.sdk.game), true);
});

const MIRROR = 'ayrport.localStorage.v1';
/** A value from the SDK's realm as plain JSON, to compare. */
const plain = (value) => JSON.parse(JSON.stringify(value));

/** Mirrors localStorage in a frame whose cloud save `saved` (null for none) the host answers. */
async function mirrored(saved, options, frameOptions) {
  const f = frame(frameOptions);
  const status = f.sdk.storage.mirror(options);
  assert.equal(f.sent[0].data.method, 'capabilities');
  f.answer(0, { canSave: true });
  await settle();
  assert.equal(f.sent[1].data.method, 'loadSave');
  f.answer(1, saved);
  return { ...f, status: await status, storage: f.local.localStorage };
}

const lastRequest = (f) => f.sent.at(-1).data;

test('storage.mirror restores the saved keys, then saves changes a second after they stop', async () => {
  const f = await mirrored({ data: { format: MIRROR, items: { 'game.level': '3', other: 'x' } }, revision: '"r1"' },
    { keys: 'game.' });
  assert.deepEqual(plain(f.status), { mirrored: true, restored: 1 });
  assert.equal(f.sent[1].data.payload.slot, 'ayrport-storage');
  assert.deepEqual(f.storage.entries(), { 'game.level': '3' });

  f.storage.setItem('game.level', '4');
  f.storage.setItem('unrelated', 'y');
  f.timers.advance(999);
  assert.equal(f.sent.length, 2);
  f.timers.advance(1);
  assert.equal(lastRequest(f).method, 'save');
  assert.deepEqual(JSON.parse(JSON.stringify(lastRequest(f).payload)), {
    slot: 'ayrport-storage', data: { format: MIRROR, items: { 'game.level': '4' } }, expectedRevision: '"r1"',
  });
  f.answer(2, { slot: 'ayrport-storage', revision: '"r2"' });
  await settle();

  // At most one save every five seconds: the next waits, on the new revision.
  f.storage.setItem('game.level', '5');
  f.timers.advance(4999);
  assert.equal(f.sent.length, 3);
  f.timers.advance(1);
  f.timers.advance(1000);
  assert.equal(f.sent.length, 4);
  assert.equal(lastRequest(f).payload.expectedRevision, '"r2"');
  assert.deepEqual({ ...lastRequest(f).payload.data.items }, { 'game.level': '5' });
  // Nothing changed since: no save.
  f.answer(3, { revision: '"r3"' });
  await settle();
  f.timers.advance(20_000);
  assert.equal(f.sent.length, 4);
});

test('storage.mirror saves at once on pagehide and when hidden, and sees writes that bypass setItem', async () => {
  const f = await mirrored(null);
  assert.deepEqual(plain(f.status), { mirrored: true, restored: 0 });
  f.storage.poke('score', '10');
  f.timers.advance(5000);
  f.timers.advance(1000);
  assert.equal(lastRequest(f).method, 'save');
  assert.equal(lastRequest(f).payload.expectedRevision, null);
  assert.deepEqual({ ...lastRequest(f).payload.data.items }, { score: '10' });
  f.answer(2, { revision: '"r1"' });
  await settle();

  f.storage.setItem('score', '11');
  f.fire('pagehide');
  assert.equal(f.sent.length, 4);
  assert.deepEqual({ ...lastRequest(f).payload.data.items }, { score: '11' });
  f.answer(3, { revision: '"r2"' });
  await settle();

  f.storage.removeItem('score');
  f.hide();
  assert.equal(f.sent.length, 5);
  assert.deepEqual({ ...lastRequest(f).payload.data.items }, {});
  assert.equal(lastRequest(f).payload.expectedRevision, '"r2"');
});

test('storage.mirror keeps both sides of a conflicting save, key by key', async () => {
  const f = await mirrored({ data: { format: MIRROR, items: { a: '1', b: '1', c: '1' } }, revision: '"r1"' });
  f.storage.setItem('a', '2');
  f.storage.removeItem('c');
  f.timers.advance(1000);
  f.fail(2, 'conflict');
  await settle();
  assert.equal(lastRequest(f).method, 'loadSave');
  // Another device changed b and added d meanwhile; this one changed a and removed c.
  f.answer(3, { data: { format: MIRROR, items: { a: '1', b: '9', c: '1', d: '4' } }, revision: '"r5"' });
  await settle();
  assert.deepEqual(f.storage.entries(), { a: '2', b: '9', d: '4' });
  assert.equal(lastRequest(f).method, 'save');
  assert.equal(lastRequest(f).payload.expectedRevision, '"r5"');
  assert.deepEqual({ ...lastRequest(f).payload.data.items }, { a: '2', b: '9', d: '4' });
  // Applying the merge is not a change of the game's: nothing more to save once it is stored.
  f.answer(4, { revision: '"r6"' });
  await settle();
  f.timers.advance(30_000);
  assert.equal(f.sent.length, 5);
});

test('storage.mirror does nothing for guests, outside Ayrport, or over a slot that holds other data', async () => {
  const guest = frame();
  const status = guest.sdk.storage.mirror();
  guest.answer(0, { canSave: false });
  assert.deepEqual(plain(await status), { mirrored: false, restored: 0, reason: 'no-cloud-saves' });

  const outside = frame({ standalone: true, storage: 'blocked' });
  assert.deepEqual(plain(await outside.sdk.storage.mirror()), { mirrored: false, restored: 0, reason: 'unavailable' });
  assert.equal(outside.sent.length, 0);

  const taken = await mirrored({ data: { level: 3 }, revision: '"r1"' });
  assert.deepEqual(plain(taken.status), { mirrored: false, restored: 0, reason: 'slot-in-use' });
  taken.storage.setItem('x', '1');
  taken.timers.advance(10_000);
  assert.equal(taken.sent.length, 2);

  const failing = frame();
  const failed = failing.sdk.storage.mirror();
  failing.fail(0, 'timeout');
  assert.deepEqual(plain(await failed), { mirrored: false, restored: 0, reason: 'timeout' });

  for (const options of [{ slot: 'not a slot' }, { keys: 3 }, { onError: 'x' }, { other: 1 }, []])
    await assert.rejects(frame().sdk.storage.mirror(options), { name: 'TypeError' });
  const twice = await mirrored(null);
  await assert.rejects(twice.sdk.storage.mirror(), { code: 'busy' });
});

test('storage.mirror reports what it cannot save, backs off, and stops when the session ends', async () => {
  const problems = [];
  const f = await mirrored(null, { slot: 'local', onError: (error) => problems.push(error.code) });
  assert.equal(f.sent[1].data.payload.slot, 'local');
  f.storage.setItem('big', 'x'.repeat(1_048_600));
  f.timers.advance(1000);
  await settle();
  assert.deepEqual(problems, ['too-large']);
  assert.equal(f.sent.length, 2);

  f.storage.setItem('big', 'small');
  f.timers.advance(10_000);
  f.timers.advance(1000);
  assert.equal(lastRequest(f).method, 'save');
  f.fail(2, 'rate-limited');
  await settle();
  assert.deepEqual(problems, ['too-large', 'rate-limited']);
  // Two failures in a row: twenty seconds before the next try.
  f.timers.advance(19_999);
  assert.equal(f.sent.length, 3);
  f.timers.advance(1);
  f.timers.advance(1000);
  assert.equal(f.sent.length, 4);

  const hooked = f.local.Storage.prototype.setItem;
  f.reply({ type: 'invalidate' });
  await settle();
  assert.equal(f.local.Storage.prototype.setItem, f.local.originals.setItem.value);
  assert.notEqual(hooked, f.local.originals.setItem.value);
  f.storage.setItem('big', 'later');
  f.fire('pagehide');
  f.timers.advance(60_000);
  assert.equal(f.sent.length, 4);
  assert.equal(f.timers.pending, 0);
});

test('storage.flush saves pending changes now; storage.stop ends the mirror without saving', async () => {
  const f = frame();
  assert.equal(await f.sdk.storage.flush(), false);
  const m = await mirrored(null);
  m.storage.setItem('a', '1');
  const flushed = m.sdk.storage.flush();
  assert.equal(lastRequest(m).method, 'save');
  m.answer(2, { revision: '"r1"' });
  assert.equal(await flushed, true);

  m.storage.setItem('a', '2');
  m.sdk.storage.stop();
  m.timers.advance(60_000);
  assert.equal(m.sent.length, 3);
  assert.equal(m.local.Storage.prototype.setItem, m.local.originals.setItem.value);
  assert.equal(await m.sdk.storage.flush(), false);
});

test('storage.flush waits for a newer checkpoint when an earlier save is in flight', async () => {
  const f = await mirrored(null);
  f.storage.setItem('level', '1');
  f.timers.advance(1000);
  f.storage.setItem('level', '2');
  let done = false;
  const flushed = f.sdk.storage.flush().then(result => { done = true; return result; });
  f.answer(2, { revision: '"r1"' });
  await settle();
  assert.equal(done, false);
  assert.equal(f.sent.length, 4);
  assert.equal(lastRequest(f).payload.expectedRevision, '"r1"');
  assert.equal(lastRequest(f).payload.data.items.level, '2');
  f.answer(3, { revision: '"r2"' });
  assert.equal(await flushed, true);
  f.sdk.storage.stop();
  assert.equal(f.timers.pending, 0);
});

test('hiding the page during a save flushes later changes without waiting for another timer', async () => {
  const f = await mirrored(null);
  f.storage.setItem('score', '1');
  f.timers.advance(1000);
  f.storage.setItem('score', '2');
  f.hide();
  f.fire('pagehide');
  f.answer(2, { revision: '"r1"' });
  await settle();
  assert.equal(f.sent.length, 4);
  assert.equal(lastRequest(f).payload.data.items.score, '2');
  f.fail(3, 'rate-limited');
  await settle();
  assert.equal(f.warnings.length, 1);
});

test('scores.format reads a score as its board does, without a request', () => {
  const f = frame();
  const format = f.sdk.scores.format;
  assert.equal(format(1234567, { format: 'integer', decimals: 0 }), '1,234,567');
  assert.equal(format(-42, {}), '-42');
  assert.equal(format(83456, { format: 'time', decimals: 0 }), '1:23.456');
  assert.equal(format(3723004, { format: 'time' }), '1:02:03.004');
  assert.equal(format(-1500, { format: 'time' }), '-0:01.500');
  assert.equal(format(1234, { format: 'decimal', decimals: 2 }), '12.34');
  assert.equal(format(5, { format: 'decimal', decimals: 3 }), '0.005');
  assert.equal(format(-1e12, { format: 'decimal', decimals: 4 }), '-100,000,000.0000');
  // Decimals out of range are clamped to 1..4, as the server keeps them.
  assert.equal(format(7, { format: 'decimal', decimals: 9 }), '0.0007');
  assert.equal(format(7, { format: 'decimal', decimals: 0 }), '0.7');
  assert.throws(() => format('12', { format: 'integer' }), { name: 'TypeError' });
  assert.throws(() => format(Number.NaN, { format: 'integer' }), { name: 'TypeError' });
  assert.equal(f.sent.length, 0);
});

test('achievements.unlock checks the id before sending it', async () => {
  const f = frame();
  for (const id of ['', 'x'.repeat(33), 'has space', 'é', 7, null, { id: 'a' }])
    await assert.rejects(f.sdk.achievements.unlock(id), { code: 'invalid-achievement' });
  assert.equal(f.sent.length, 0);
  const unlock = f.sdk.achievements.unlock('A-b_9');
  const result = { id: 'A-b_9', name: 'First win', unlockedAt: '2026-12-10T00:00:00Z', newlyUnlocked: true };
  f.reply({ type: 'response', id: f.sent[0].data.id, ok: true, result });
  assert.deepEqual(await unlock, result);
});

test('only a valid embedded project challenge suppresses all full-game services', async () => {
  const route = `ayrport_origin=${APP}&ayrport_nonce=${NONCE}`;
  const hash = `#ayrport_gamelet=quick-catch&${route}`;
  const { sdk, sent } = frame({ hash });
  assert.equal(sdk.game.gamelet, 'quick-catch');
  assert.equal(sdk.configure(APP, NONCE), false);
  assert.equal(sdk.game.ready(), false);
  await assert.rejects(sdk.capabilities(), { code: 'unavailable' });
  await assert.rejects(sdk.saves.load({ slot: 'main' }), { code: 'unavailable' });
  assert.equal(sent.length, 0);
  assert.equal(frame({ hash, standalone: true }).sdk.game.gamelet, null);
  for (const suffix of ['', 'A', 'a--b', 'a'.repeat(65), 'bad/path', 'a&ayrport_gamelet=another']) {
    const full = frame({ hash: `#${route}&ayrport_gamelet=${suffix}` });
    assert.equal(full.sdk.game.gamelet, null);
    assert.equal(full.sdk.game.ready(), true);
    assert.equal(full.sent[0].origin, APP);
  }
  // Ordinary anchor links with no explicit launch route keep their existing session.
  const regular = frame({ hash: '#ayrport_gamelet=quick-catch' });
  assert.equal(regular.sdk.game.gamelet, null);
  assert.equal(regular.sdk.game.ready(), true);
  for (const origin of ['http://remote.example', 'https://app.test/path', 'https://user@app.test']) {
    const other = frame({ hash: hash.replace(APP, origin) });
    assert.equal(other.sdk.game.gamelet, null);
    assert.equal(other.sdk.game.ready(), false);
  }
});

test('the web example uses only the parent gamelet channel, pauses its timer and completes once', async () => {
  const { playChallenge } = await import('../../examples/web-game/gamelet.mjs');
  const hash = `#ayrport_origin=${APP}&ayrport_nonce=${NONCE}&ayrport_gamelet=quick-catch`;
  const { sdk, parent, sent, timers } = frame({ hash });
  let handler, now = 0, resets = 0, paused = true;
  const host = {
    parent, location: { hash }, setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout,
    performance: { now: () => now },
    addEventListener(name, callback) { assert.equal(name, 'message'); handler = callback; },
    removeEventListener(name, callback) { assert.equal(handler, callback); handler = null; },
  };
  const round = playChallenge(host, sdk.game.gamelet, () => resets++, value => { paused = value; });
  const send = (event, payload = {}, override = {}) => handler({ origin: APP, source: parent,
    data: { event, type: 'ayrport.gamelet.v1', nonce: NONCE, payload }, ...override });
  const tick = ms => { now += ms; timers.advance(ms); };
  send('initialize', {}, { source: {} });
  send('initialize', {}, { origin: 'https://fake.example' });
  send('initialize', {}, { data: { event: 'initialize', type: 'ayrport.gamelet.v1', nonce: 'other' } });
  send('initialize', {}, { data: { event: 'initialize', type: 'ayrport.bridge', nonce: NONCE } });
  assert.equal(sent.length, 0);
  send('initialize', { paused: true });
  send('initialize');
  assert.equal(resets, 1);
  assert.equal(paused, true);
  send('resume');
  assert.equal(paused, false);
  tick(8000);
  send('pause');
  round.win();
  tick(30000);
  assert.equal(round.active(), false);
  send('resume');
  tick(11999);
  assert.equal(round.active(), true);
  tick(1);
  assert.equal(sent.at(-1).data.payload.outcome, 'timeout');
  send('restart');
  round.win();
  round.win();
  assert.equal(sent.at(-1).data.payload.outcome, 'won');
  assert.deepEqual(sent.map(({ data }) => data.event),
    ['ready', 'started', 'completed', 'ready', 'started', 'completed']);
  assert.ok(sent.every(({ data, origin }) => data.nonce === NONCE &&
    data.type === 'ayrport.gamelet.v1' && origin === APP));
  send('restart');
  send('dispose');
  assert.equal(timers.pending, 0);
  assert.equal(handler, null);
});

test('story excerpts never inherit a full SDK session or enable player services', async () => {
  for (const hash of [
    '#ayrport_excerpt=signal&excerpt_origin=' + encodeURIComponent(APP) + '&excerpt_nonce=' + NONCE,
    '#ayrport_excerpt=&ayrport_origin=' + encodeURIComponent(APP) + '&ayrport_nonce=' + NONCE,
    '#excerpt_origin=' + encodeURIComponent(APP), '#excerpt_nonce=stale',
  ]) {
    const f = frame({ hash });
    assert.equal(f.sdk.configure(APP, NONCE), false);
    assert.equal(f.sdk.game.ready(), false);
    await assert.rejects(f.sdk.saves.load({ slot: 'autosave' }), { code: 'unavailable' });
    await assert.rejects(f.sdk.saves.save({ slot: 'autosave', data: {} }), { code: 'unavailable' });
    await assert.rejects(f.sdk.achievements.unlock('won'), { code: 'unavailable' });
    assert.equal(f.sent.length, 0);
  }
  const full = frame({ hash: '#ayrport_continue=signal' });
  assert.equal(full.sdk.game.ready(), true);
});
