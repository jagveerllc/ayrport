// SPDX-License-Identifier: Apache-2.0
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import { webcrypto } from 'node:crypto';

const source = readFileSync(new URL('./bridge.js', import.meta.url), 'utf8');
const origin = 'http://127.0.0.1:8715';
const nonce = 'sample-launch-nonce';
const story = {
  id: 'wren-hill',
  scenes: ['signal', 'window', 'postcard'].map(id => ({ id })),
  excerpts: [{ slug: 'blue-window', scenes: ['signal', 'window'], routeId: 'postcard' }],
};
const bookmark = sceneId => ({ storyId: story.id, formatVersion: 1, sceneId, revealed: false, completed: false, offsetSeconds: 0 });
const stored = (sceneId = 'window') => ({ revision: 'prior', data: bookmark(sceneId) });
const conflict = () => Object.assign(new Error('Different revision'), { code: 'conflict' });
const key = 'ayrport.story.v1.' + story.id;
const sampleHash = '#ayrport_excerpt=blue-window&excerpt_nonce=' + nonce + '&excerpt_origin=' + encodeURIComponent(origin);

function browser({ hash = '', sdk, framed = false, storage = new Map(), location = origin, crypto = webcrypto, launch, project = story } = {}) {
  const messages = [], statuses = [], commands = [];
  let receive, cleanUrl, reads = 0;
  const parent = { postMessage: (message, target) => messages.push({ message, target }) };
  const window = {
    location: new URL(location + '/index.html' + hash),
    history: { replaceState: (_, __, url) => cleanUrl = url },
    Ayrport: sdk, crypto, setTimeout, clearTimeout,
    sessionStorage: { getItem: k => launch?.[k.split('.').at(-1)] },
    get localStorage() {
      reads++;
      if (!storage) throw new Error('Blocked storage');
      return {
        getItem: k => storage.get(k) ?? null,
        setItem: (k, value) => storage.set(k, value)
      };
    },
    addEventListener: (name, fn) => { if (name === 'message') receive = fn; },
    removeEventListener: (name, fn) => { if (name === 'message' && receive === fn) receive = null; }
  };
  window.parent = framed ? parent : window;
  runInNewContext(source, { window, URL, URLSearchParams });
  return {
    api: window.AyrportStories,
    open: () => window.AyrportStories.open(project, {
      onStatus: value => statuses.push(value),
      onCommand: value => commands.push(value)
    }),
    messages, statuses, commands, storage,
    get url() { return cleanUrl; },
    get reads() { return reads; },
    send(type, payload = {}, event = {}, fields = {}) {
      receive?.({ source: parent, origin, data: { channel: 'ayrport.excerpt.v1', type, payload,
        nonce, slug: 'blue-window', ...fields }, ...event });
    }
  };
}

function host(overrides = {}, caps = { canSave: true }) {
  const progress = [], loads = [], writes = [];
  let ready = 0;
  const sdk = {
    capabilities: async () => caps,
    game: { loadingProgress: amount => progress.push(amount), ready: () => ++ready },
    saves: {
      load(options) { loads.push(options); return overrides.load?.(options) ?? null; },
      save(options) {
        writes.push(options);
        return overrides.save?.(options) ?? { revision: 'revision-' + writes.length };
      },
    }
  };
  return { ...browser({ framed: true, sdk }), writes, progress, loads, get ready() { return ready; } };
}

test('device bookmarks survive a file launch, reload and restore by scene ID', async () => {
  const storage = new Map();
  const first = await browser({ location: 'file://', storage }).open();
  assert.equal(first.state, 'device');
  assert.equal(first.bookmark, null);
  await first.save({ sceneId: 'window', revealed: true, offsetSeconds: 6.5 });
  const second = await browser({ location: 'file://', storage }).open();
  assert.equal(second.bookmark.sceneId, 'window');
  assert.equal(second.bookmark.revealed, true);
  assert.equal(second.bookmark.offsetSeconds, 6.5);
  assert.equal(storage.size, 1);
});

test('unavailable storage and foreign or obsolete saves cannot be overwritten', async () => {
  for (const data of [false, 'broken', 'null', JSON.stringify(stored('moved')),
    JSON.stringify({ revision: 'prior', data: { ...bookmark('signal'), revealed: 1 } }),
    JSON.stringify({ revision: 'prior', data: { ...bookmark('signal'), formatVersion: 2 } }),
    JSON.stringify({ revision: 'prior', data: { ...bookmark('signal'), storyId: 'another' } })]) {
    const storage = data && new Map([[key, data]]);
    const session = await browser({ storage }).open();
    assert.equal(session.state, 'unavailable');
    assert.equal(await session.save(bookmark('window')), null);
    if (storage) assert.equal(storage.get(key), data);
  }
});

test('device saves handle older browsers and report blocked writes accurately', async () => {
  const site = browser({ crypto: { getRandomValues: values => webcrypto.getRandomValues(values) } });
  const session = await site.open();
  await session.save(bookmark('window'));
  const first = site.storage.get(key);
  assert.match(JSON.parse(first).revision, /^[a-f0-9]{32}$/);
  site.storage.set = () => { throw new Error('Storage full'); };
  await session.save(bookmark('postcard'));
  assert.equal(session.state, 'failed');
  assert.equal(session.bookmark.sceneId, 'window');
  assert.equal(site.storage.get(key), first);
  delete site.storage.set;
  await session.retry();
  assert.equal(session.state, 'device');
  assert.equal(session.bookmark.sceneId, 'postcard');
});

test('standalone handoff cannot silently replace an in-progress bookmark', async () => {
  const site = browser({ hash: '#ayrport_continue=blue-window' });
  site.storage.set(key, JSON.stringify(stored()));
  const session = await site.open();
  assert.equal(site.url, '/index.html');
  assert.equal(session.routeId, 'postcard');
  assert.equal(session.state, 'protected');
  assert.equal(await session.save(bookmark('postcard')), null);
  assert.equal(JSON.parse(site.storage.get(key)).data.sceneId, 'window');
  await session.adopt(bookmark('postcard'));
  assert.equal(session.state, 'device');
  assert.equal(JSON.parse(site.storage.get(key)).data.sceneId, 'postcard');
});

test('invalid handoffs never open or access local storage', async () => {
  for (const hash of ['#ayrport_continue=postcard', '#ayrport_continue=blue-window&ayrport_continue=blue-window',
    '#ayrport_continue=blue-window&routeId=signal', '#ayrport_gamelet=trial',
    '#ayrport_excerpt=oops', '#excerpt_origin=oops', sampleHash]) {
    const site = browser({ hash });
    await assert.rejects(site.open(), /unavailable/);
    assert.equal(site.reads, 0);
  }
  const badStory = { ...story, excerpts: [{ ...story.excerpts[0], routeId: 'missing' }] };
  assert.throws(() => browser().api.findExcerpt(badStory, 'blue-window'), /unavailable/);
});

test('local excerpt launch rejects forged origins, nonce and mixed launch modes', async () => {
  for (const hash of [sampleHash.replace('127.0.0.1', 'other.example'), sampleHash.replace(nonce, 'short'),
    sampleHash + '&ayrport_origin=' + origin, sampleHash + '&ayrport_continue=blue-window',
    sampleHash + '&excerpt_nonce=' + nonce]) {
    const site = browser({ hash, framed: true });
    await assert.rejects(site.open(), /unavailable/);
    assert.equal(site.messages.length, 0);
    assert.equal(site.reads, 0);
  }
});

test('two open readers detect competing saves and require an explicit choice', async () => {
  const shared = browser();
  const [first, second] = await Promise.all([shared.open(), shared.open()]);
  await first.save(bookmark('signal'));
  await second.save(bookmark('window'));
  assert.equal(second.state, 'conflict');
  assert.equal(shared.statuses.at(-1).local.sceneId, 'window');
  assert.equal(shared.statuses.at(-1).remote.sceneId, 'signal');
  assert.equal((await second.resolveConflict('remote')).sceneId, 'signal');
  assert.equal(second.state, 'device');
});

test('Ayrport autosave uses the loaded revision and reports success only after a confirmed write', async () => {
  const site = host({ load: () => stored() });
  const session = await site.open();
  session.ready();
  assert.equal(site.ready, 1);
  assert.equal(site.progress.length, 1);
  assert.equal(site.loads[0].slot, 'autosave');
  assert.equal(session.bookmark.sceneId, 'window');
  const writing = session.save(bookmark('postcard'));
  assert.equal(session.state, 'saving');
  assert.equal(session.bookmark.sceneId, 'window');
  await writing;
  assert.equal(site.writes[0].expectedRevision, 'prior');
  assert.equal(site.writes[0].slot, 'autosave');
  assert.equal(session.state, 'saved');
  assert.equal(session.bookmark.sceneId, 'postcard');
});

test('Ayrport guest authorization is distinct from cloud support', async () => {
  const guest = host({}, { canSave: false, canAutosaveLocally: true });
  const session = await guest.open();
  await session.save(bookmark('signal'));
  assert.equal(session.state, 'device');
  assert.equal(guest.writes.length, 1);
  const denied = host({}, { canSave: false });
  assert.equal((await denied.open()).state, 'unavailable');
  assert.equal(denied.loads.length, 0);
  const broken = host({ load: () => { throw new Error('No connection'); } });
  assert.equal((await broken.open()).state, 'unavailable');
  assert.equal(broken.storage.size, 0);
});

test('a malformed write acknowledgment never changes the confirmed checkpoint', async () => {
  const site = host({ load: () => stored(), save: () => ({}) });
  const session = await site.open();
  await session.save(bookmark('postcard'));
  assert.equal(session.state, 'failed');
  assert.equal(session.bookmark.sceneId, 'window');
});

test('new progress during an in-flight save is coalesced and ordered', async () => {
  const first = Promise.withResolvers();
  const site = host({ save: () => site.writes.length === 1 ? first.promise : { revision: 'b' } });
  const session = await site.open();
  const write = session.save(bookmark('signal'));
  const middle = session.save(bookmark('window'));
  const last = session.save(bookmark('postcard'));
  assert.equal(site.writes.length, 1);
  first.resolve({ revision: 'a' });
  await Promise.all([write, middle, last]);
  assert.equal(site.writes.length, 2);
  assert.equal(site.writes[1].expectedRevision, 'a');
  assert.equal(site.writes[1].data.sceneId, 'postcard');
});

test('a transient failure retries the identical request before later checkpoints', async () => {
  const site = host({ save: () => {
    if (site.writes.length === 1) throw Object.assign(new Error(), { code: 'timeout' });
  } });
  const session = await site.open();
  await session.save(bookmark('signal'));
  assert.equal(session.state, 'failed');
  assert.equal(session.bookmark, null);
  await session.save(bookmark('window'));
  await session.retry();
  assert.equal(site.writes.length, 3);
  assert.equal(site.writes[0], site.writes[1]);
  assert.notEqual(site.writes[0].requestKey, site.writes[2].requestKey);
  assert.equal(session.bookmark.sceneId, 'window');
});

test('conflict resolution reuses the remote revision only after adopting local progress', async () => {
  const site = host({ load: () => site.loads.length === 1 ? null : stored(),
    save: () => { if (site.writes.length === 1) throw conflict(); } });
  const session = await site.open();
  await session.save(bookmark('signal'));
  assert.equal(session.state, 'conflict');
  assert.equal(await session.retry(), null);
  assert.equal(site.writes.length, 1);
  await session.resolveConflict('local');
  assert.equal(site.writes[1].data.sceneId, 'signal');
  assert.equal(site.writes[1].expectedRevision, 'prior');
  assert.equal(session.state, 'saved');
});

test('sample is lifecycle only and ignores unrelated sessions or commands', async () => {
  const site = browser({ hash: sampleHash, framed: true, sdk: {
    capabilities: () => assert.fail('No save services in excerpts')
  } });
  const opening = site.open();
  assert.equal(site.messages[0].target, origin);
  assert.equal(site.messages[0].message.type, 'hello');
  const options = { paused: false, muted: true, reducedMotion: true };
  site.send('initialize', { ...options, muted: false }, { source: {} });
  site.send('initialize', { ...options, muted: false }, { origin: 'https://other.example' });
  site.send('initialize', { ...options, muted: false }, {}, { nonce: 'different-nonce' });
  site.send('initialize', { ...options, muted: false }, {}, { slug: 'other' });
  site.send('initialize', options);
  const session = await opening;
  assert.equal(session.mode, 'excerpt');
  assert.equal(session.muted, true);
  assert.equal(session.reducedMotion, true);
  assert.equal(session.bookmark, null);
  session.ready();
  session.started();
  site.send('pause');
  site.send('initialize', options);
  assert.equal(session.paused, true);
  site.send('mute', { muted: false });
  assert.equal(session.muted, false);
  site.send('resume');
  site.send('win');
  assert.equal(session.paused, false);
  assert.equal(await session.save(bookmark('signal')), null);
  assert.equal(await session.adopt(bookmark('window')), null);
  assert.equal(site.reads, 0);
  session.finished();
  session.finished();
  site.send('restart');
  session.finished();
  site.send('dispose');
  site.send('pause');
  assert.deepEqual(site.messages.map(m => m.message.type), ['hello', 'ready', 'started', 'finished', 'finished']);
  assert.deepEqual(site.commands.map(m => m.type), ['pause', 'mute', 'resume', 'restart', 'dispose']);
});

test('isolated launch accepts only the exact parent, nonce and control channel', async () => {
  const launch = { origin, nonce };
  const site = browser({ hash: '#ayrport_continue=blue-window', framed: true,
    location: 'https://isolated.example', sdk: {
      game: { loadingProgress() {} }, capabilities: async () => ({ canSave: true }),
      saves: { load: async () => stored() },
    }, launch });
  const session = await site.open();
  assert.equal(session.routeId, 'postcard');
  assert.equal(session.state, 'protected');
  const pause = { protocol: 'ayrport.bridge', version: 2, event: 'story.control', data: { type: 'pause' } };
  site.send('event', {}, { source: {} }, pause);
  site.send('event', {}, { origin: 'https://other.example' }, pause);
  site.send('event', {}, {}, { ...pause, nonce: 'wrong' });
  site.send('event', {}, {}, { ...pause, data: { type: 'choose' } });
  site.send('event', {}, {}, pause);
  session.dispose();
  site.send('event', {}, {}, pause);
  assert.deepEqual(site.commands.map(v => v.type), ['pause']);
});

test('a full reader opts into speed before ready and only accepts supported numbers from its host', async () => {
  const site = browser({ framed: true, location: 'https://isolated.example', launch: { origin, nonce },
    sdk: {
      capabilities: async () => ({}),
      game: { loadingProgress() {}, ready() { assert.equal(site.messages[0].message.event, 'storySpeed'); } },
    },
  });
  const session = await site.open();
  session.ready({ playbackSpeed: true });
  const [{message, target}] = site.messages;
  assert.equal(target, origin);
  assert.deepEqual({...message}, {protocol:'ayrport.bridge', version:2, type:'lifecycle', event:'storySpeed', nonce});
  const speed = rate => ({protocol:'ayrport.bridge', version:2, event:'story.control', data:{type:'speed', rate}});
  for (const rate of [0, 2.5, 1.1, -1, NaN, '1.5', null]) site.send('event', {}, {}, speed(rate));
  site.send('event', {}, {origin:'https://other.example'}, speed(1.5));
  site.send('event', {}, {}, {...speed(1.5), nonce:'wrong'});
  site.send('event', {}, {}, speed(1.75));
  session.dispose();
  site.send('event', {}, {}, speed(2));
  assert.deepEqual(site.commands.map(command => ({...command})), [{type:'speed', rate:1.75}]);
});

test('new origin can play an excerpt but cannot read a stale player save', async () => {
  const site = browser({ hash: sampleHash, framed: true, location: 'https://sandbox.example',
    launch: { origin, nonce }, sdk: { capabilities: () => assert.fail('No game SDK access') } });
  const pending = site.open();
  site.send('initialize', { paused: true, muted: true, reducedMotion: false });
  const session = await pending;
  assert.equal(session.mode, 'excerpt');
  assert.equal(await session.save(bookmark('window')), null);
  assert.equal(site.reads, 0);
  session.dispose();
  for (const bad of ['null', '*', 'https://app.example/path', 'http://app.example']) {
    const site = browser({ hash: sampleHash.replace(encodeURIComponent(origin), encodeURIComponent(bad)),
      framed: true, location: 'https://sandbox.example' });
    await assert.rejects(site.open(), /unavailable/);
  }
});

test('scene migrations restore exact paths and chapter recovery requires explicit adoption', async () => {
  const project = { ...story, migrations: { retired: 'signal' }, scenes: [
    { id: 'signal', choices: [{ id: 'follow', next: 'window' }, { id: 'leave', next: 'postcard' }] },
    { id: 'window', chapterId: 'lane', paragraphIds: ['one', 'two'] }, { id: 'postcard' }
  ] };
  const site = browser({ project });
  site.storage.set(key, JSON.stringify({ revision: 'old', data: { ...bookmark('window'), chapterId: 'lane',
    paragraphId: 'two', history: ['retired'], choiceIds: ['follow'] } }));
  const first = await site.open();
  assert.deepEqual([...first.bookmark.history], ['signal']);
  assert.equal(first.bookmark.paragraphId, 'two');
  await assert.rejects(first.save({ ...bookmark('window'), history: ['signal'], choiceIds: ['leave'] }));
  const changes = { revision: 'old', data: { ...bookmark('removed'), chapterId: 'lane' } };
  site.storage.set(key, JSON.stringify(changes));
  const second = await site.open();
  assert.equal(second.bookmark.sceneId, 'window');
  assert.equal(second.state, 'protected');
  await second.save(bookmark('postcard'));
  assert.equal(site.storage.get(key), JSON.stringify(changes));
  await second.adopt(bookmark('window'));
  assert.equal(JSON.parse(site.storage.get(key)).data.sceneId, 'window');
});

test('cross-site storage fallback accepts only an exact v2 route and removes its fragment', async () => {
  const grant = 'ayrport_origin=' + encodeURIComponent(origin) + '&ayrport_nonce=' + nonce;
  const sdk = { game: {loadingProgress() {}}, capabilities: async () => ({canSave: false}) };
  const framed = {framed:true, location:'https://isolated.example', sdk};
  for (const suffix of ['', '&ayrport_continue=blue-window']) {
    const site = browser({...framed, hash:'#' + grant + suffix});
    const session = await site.open();
    assert.equal(session.routeId, suffix ? 'postcard' : null);
    assert.equal(site.url, '/index.html');
    assert.equal(site.reads, 0);
  }
  for (const hash of [
    '#' + grant + '&ayrport_continue=blue-window&extra=1',
    '#' + grant + '&ayrport_continue=arbitrary',
    '#' + grant + '&ayrport_nonce=' + nonce,
    '#ayrport_origin=' + encodeURIComponent(origin) + '&ayrport_continue=blue-window',
    '#ayrport_continue=blue-window&ayrport_nonce=' + nonce,
    '#' + grant.replace(nonce, 'short'),
    '#ayrport_origin=*&ayrport_nonce=' + nonce,
  ]) await assert.rejects(browser({...framed, hash}).open(), /unavailable/);
  await assert.rejects(browser({hash:'#' + grant}).open(), /unavailable/);
});
