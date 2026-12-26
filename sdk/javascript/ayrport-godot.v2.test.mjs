import assert from 'node:assert/strict';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const sdk = fileURLToPath(new URL('..', import.meta.url));
const addon = join(sdk, 'godot/addons/ayrport');
const script = readFileSync(join(addon, 'web/ayrport-godot.v2.js'), 'utf8');

function files(directory) {
  return readdirSync(directory).flatMap((name) => {
    const path = join(directory, name);
    return statSync(path).isDirectory() ? files(path) : [path];
  });
}

test('the add-on ships the SDK as it is, and the cloud save demo the add-on as it is', () => {
  assert.equal(readFileSync(join(addon, 'web/ayrport.v2.js'), 'utf8'),
    readFileSync(join(sdk, 'javascript/ayrport.v2.js'), 'utf8'), 'copy sdk/javascript/ayrport.v2.js into web/');
  const demo = join(sdk, '../examples/cloud-save-demo/addons/ayrport');
  const names = (directory) => files(directory).map((path) => relative(directory, path)).sort();
  assert.deepEqual(names(demo), names(addon));
  for (const name of names(addon))
    assert.ok(readFileSync(join(addon, name)).equals(readFileSync(join(demo, name))), `${name} differs in the demo`);
});

/** The adapter in a page whose `Ayrport` is a fake that records calls; `shell` adds Godot's status elements. */
function page({ ayrport = fakeAyrport(), shell = false, readyState = 'complete' } = {}) {
  const observers = [];
  const elements = new Map();
  const document = {
    readyState,
    getElementById: (id) => elements.get(id) ?? null,
    addEventListener: (name, callback) => { if (name === 'DOMContentLoaded') document.loaded = callback; },
  };
  if (shell) {
    const body = {};
    const status = { isConnected: true, parentNode: body };
    const attributes = {};
    const progress = { getAttribute: (name) => attributes[name] ?? null };
    elements.set('status', status).set('status-progress', progress);
    document.shell = {
      set(value, max) { attributes.value = String(value); attributes.max = String(max); notify(progress); },
      start() { status.isConnected = false; notify(body); },
    };
  }
  function notify(target) {
    for (const observer of observers.filter((o) => o.target === target && o.active)) observer.callback();
  }
  class MutationObserver {
    constructor(callback) { this.callback = callback; observers.push(this); }
    observe(target) { this.target = target; this.active = true; }
    disconnect() { this.active = false; }
  }
  const window = { Ayrport: ayrport, document, MutationObserver };
  vm.runInNewContext(script, { window, Promise, JSON, Object, Number });
  return { adapter: window.AyrportGodotV2, ayrport, document, observers };
}

function fakeAyrport() {
  const calls = [];
  const handlers = { message: [], disconnect: [] };
  const record = (name) => (...args) => { calls.push([name, ...args]); return Promise.resolve({ from: name }); };
  return {
    version: 2, calls, handlers,
    capabilities: record('capabilities'), player: record('player'),
    game: {
      loadingProgress: (fraction) => {
        if (!Number.isFinite(fraction)) throw new TypeError('bad');
        calls.push(['loadingProgress', fraction]); return true;
      },
      ready: () => { calls.push(['ready']); return true; },
    },
    saves: { load: record('saves.load'), save: record('saves.save'), list: record('saves.list'), delete: record('saves.delete') },
    preferences: { load: record('preferences.load'), update: record('preferences.update') },
    scores: { submit: record('scores.submit'), mine: record('scores.mine'), leaderboard: record('scores.leaderboard') },
    achievements: { unlock: record('achievements.unlock'), list: record('achievements.list') },
    multiplayer: {
      create: record('create'), join: record('join'), read: record('read'), send: record('send'), leave: record('leave'),
      invitation: record('invitation'), invite: record('invite'),
      connect: record('connect'), broadcast: record('broadcast'), disconnect: record('disconnect'),
      onMessage: (callback) => { handlers.message.push(callback); return () => handlers.message.splice(0); },
      onDisconnect: (callback) => { handlers.disconnect.push(callback); return () => handlers.disconnect.splice(0); },
    },
  };
}

const answer = (adapter, method, payload = {}) => new Promise((resolve) =>
  adapter.request('id1', method, JSON.stringify(payload), (json) => resolve(JSON.parse(json))));

test('requests map to the SDK and answer GDScript with JSON', async () => {
  const { adapter, ayrport } = page();
  assert.deepEqual(await answer(adapter, 'loadSave', { slot: 'main' }), { id: 'id1', ok: true, result: { from: 'saves.load' } });
  await answer(adapter, 'realtimeSend', { data: { x: 1 } });
  await answer(adapter, 'updatePreferences', { patch: { volume: 1 } });
  await answer(adapter, 'submitScore', { board: 'b', score: 3 });
  await answer(adapter, 'unlockAchievement', { achievement: 'first_win' });
  await answer(adapter, 'listAchievements');
  await answer(adapter, 'getInvitation');
  await answer(adapter, 'inviteToRoom', { roomId: 'r' });
  assert.deepEqual(JSON.parse(JSON.stringify(ayrport.calls)), [
    ['saves.load', { slot: 'main' }], ['broadcast', { x: 1 }], ['preferences.update', { patch: { volume: 1 } }],
    ['scores.submit', { board: 'b', score: 3 }],
    ['achievements.unlock', 'first_win'], ['achievements.list'],
    ['invitation'], ['invite', { roomId: 'r' }],
  ]);
});

test('failures answer with a code, and always after the call returned', async () => {
  const { adapter, ayrport } = page();
  ayrport.player = () => Promise.reject(Object.assign(new Error('Sign in.'), { code: 'sign-in-required' }));
  let answered = false;
  const pending = new Promise((resolve) => adapter.request('id2', 'getToken', '{}', (json) => {
    answered = true; resolve(JSON.parse(json));
  }));
  assert.equal(answered, false, 'never synchronously');
  assert.deepEqual(await pending, { id: 'id2', ok: false, error: { code: 'unsupported-method', message: 'Unsupported Ayrport operation.' } });
  assert.equal((await answer(adapter, 'getPlayer')).error.code, 'sign-in-required');
  assert.equal((await new Promise((resolve) => adapter.request('id3', 'loadSave', '[1]', (json) => resolve(JSON.parse(json))))).error.code, 'invalid-request');
  assert.equal((await new Promise((resolve) => adapter.request('id4', 'loadSave', '{', (json) => resolve(JSON.parse(json))))).error.code, 'invalid-request');
  assert.equal((await new Promise((resolve) => adapter.request('id5', 'constructor', '{}', (json) => resolve(JSON.parse(json))))).error.code, 'unsupported-method');
  const without = page({ ayrport: null });
  assert.equal((await answer(without.adapter, 'getPlayer')).error.code, 'unavailable');
  assert.equal(without.adapter.subscribe(() => {}), 0);
  assert.equal(without.adapter.ready(), false);
  assert.equal(without.adapter.loadingProgress(0.5), false);
});

test('loading progress and ready pass through, and a bad fraction never throws into the engine', () => {
  const { adapter, ayrport } = page();
  assert.equal(adapter.loadingProgress(0.25), true);
  assert.equal(adapter.loadingProgress('nonsense'), false);
  assert.equal(adapter.ready(), true);
  assert.deepEqual(ayrport.calls, [['loadingProgress', 0.25], ['ready']]);
});

test("the engine's download in Godot's shell becomes loading progress until the engine starts", () => {
  const { ayrport, document, observers } = page({ shell: true });
  document.shell.set(10, 40);
  document.shell.set(40, 40);
  document.shell.start();
  assert.ok(observers.every((observer) => !observer.active), 'both observers are disconnected');
  document.shell.set(20, 40);
  assert.deepEqual(ayrport.calls, [['loadingProgress', 0], ['loadingProgress', 0.25], ['loadingProgress', 1]]);
  // Before the page has loaded, it waits for it; a page without Godot's shell reports nothing.
  const early = page({ shell: true, readyState: 'loading' });
  assert.equal(early.ayrport.calls.length, 0);
  early.document.loaded();
  assert.deepEqual(early.ayrport.calls, [['loadingProgress', 0]]);
  assert.deepEqual(page({ shell: false }).ayrport.calls, []);
});

test('room events reach the subscriber as JSON until it unsubscribes', () => {
  const { adapter, ayrport } = page();
  const events = [];
  const id = adapter.subscribe((json) => events.push(JSON.parse(json)));
  ayrport.handlers.message[0]({ playerId: 'p', data: { x: 1 } });
  ayrport.handlers.disconnect[0]({ roomId: 'r' });
  assert.deepEqual(events, [
    { event: 'multiplayer.message', data: { playerId: 'p', data: { x: 1 } } },
    { event: 'multiplayer.disconnected', data: { roomId: 'r' } },
  ]);
  adapter.unsubscribe(id);
  assert.equal(ayrport.handlers.message.length, 0);
  assert.equal(Object.isFrozen(adapter), true);
});

test('the Godot adapter exposes the challenge selector only for a gamelet launch', () => {
  const ayrport = fakeAyrport();
  assert.equal(page({ ayrport }).adapter.gamelet, '');
  ayrport.game.gamelet = 'quick-catch';
  assert.equal(page({ ayrport }).adapter.gamelet, 'quick-catch');
});
