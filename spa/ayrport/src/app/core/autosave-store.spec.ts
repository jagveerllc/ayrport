import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { of, throwError } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AutosaveStore, forgetAutosaves } from './autosave-store';
import { PlayerBridge } from './player-bridge';

const slot = { slot: 'autosave' };
const first = { ...slot, expectedRevision: null, data: { level: 3 }, requestKey: 'first' };
const next = { ...first, expectedRevision: '"r1"', data: { level: 4 }, requestKey: 'next' };
const initialSave = { data: first.data, revision: '"r1"', updatedAt: '2026-01-01T00:00:00Z' };
const nextSave = { data: next.data, revision: '"r2"', updatedAt: '2026-01-01T00:01:00Z' };

beforeEach(() => {
  vi.stubGlobal('indexedDB', new IDBFactory());
  vi.stubGlobal('IDBKeyRange', IDBKeyRange);
});
afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function store(owner: string | null = null, game = 'one', preview = false) {
  return new AutosaveStore(window.indexedDB, game, owner, preview);
}

let serial = 0;
function start(storage: AutosaveStore, http: Record<string, unknown> = {}, preview = false) {
  const origin = 'https://launch-' + ++serial + '.games.example';
  const nonce = '1234567890abcdef' + serial;
  const app = new EventTarget();
  const child = { postMessage: vi.fn() };
  const sameSession = vi.fn(() => true);
  const bridge = new PlayerBridge(
    { contentWindow: child } as unknown as HTMLIFrameElement,
    app as Window,
    http as unknown as HttpClient,
    'one',
    {
      contentOrigin: origin,
      bridgeNonce: nonce,
      canSave: !storage.guest,
      embedUrl: origin,
      expiresAt: '',
    },
    sameSession,
    preview,
    {},
    storage
  );
  const request = async (method: string, payload: unknown) => {
    const id = 'r' + ++serial;
    app.dispatchEvent(
      new MessageEvent('message', {
        source: child as unknown as Window,
        origin,
        data: {
          protocol: 'ayrport.bridge',
          version: 2,
          type: 'request',
          nonce,
          method,
          payload,
          id,
        },
      })
    );
    const reply = () => child.postMessage.mock.calls.find(([response]) => response.id === id);
    await vi.waitFor(() => expect(reply()?.[1]).toBe(origin), { interval: 5 });
    return reply()![0];
  };
  return { bridge, request, sameSession };
}

describe('guest autosaves on the trusted origin', () => {
  it('allows just one guest slot, isolates each game, resumes on a fresh launch and clears durably', async () => {
    const guest = start(store());
    expect((await guest.request('capabilities', {})).result).toMatchObject({
      canSave: false,
      canAutosaveLocally: true,
      canPreferences: false,
      canPreferencesLocally: true,
    });
    for (const reply of [
      await guest.request('save', { ...first, slot: 'main' }),
      await guest.request('listSlots', {}),
      await guest.request('submitScore', { board: 'main', score: 1 }),
      await start(store(), {}, true).request('loadSave', slot),
    ])
      expect(reply).toMatchObject({ ok: false, error: { code: 'sign-in-required' } });
    const saved = (await guest.request('save', first)).result;
    expect(saved.local).toBe(true);
    expect((await guest.request('save', first)).result).toEqual(saved);
    expect((await guest.request('save', { ...first, data: 4 })).error.code).toBe(
      'request-key-reused'
    );
    guest.bridge.dispose();
    expect(await store(null, 'two').guestRequest('loadSave', slot)).toBeNull();
    const fresh = start(store());
    expect((await fresh.request('loadSave', slot)).result).toMatchObject({
      data: first.data,
      revision: saved.revision,
    });
    await fresh.request('deleteSave', { ...slot, expectedRevision: saved.revision });
    expect(await store().guestRequest('loadSave', slot)).toBeNull();
  });

  it('keeps a guest’s settings for each game between launches, with the server’s rules and answers', async () => {
    const guest = start(store());
    const load = async (from = guest) => (await from.request('loadPreferences', {})).result;
    const update = (patch: unknown) => guest.request('updatePreferences', { patch });
    expect(await load()).toEqual({ data: {}, revision: 0, updatedAt: null });
    const saved = (await update({ volume: 0.4, muted: true, name: 'Ada' })).result;
    expect(saved).toEqual({
      data: { volume: 0.4, muted: true, name: 'Ada' },
      revision: 1,
      updatedAt: expect.any(String),
    });
    expect((await update({ volume: 0.4, missing: null })).result).toEqual(saved);
    expect((await update({ muted: null })).result).toMatchObject({
      data: { volume: 0.4, name: 'Ada' },
      revision: 2,
    });
    const refused = { ok: false, error: { code: 'invalid-preferences' } };
    expect(await update({ nested: {} })).toMatchObject(refused);
    // The limit is on the merged settings too: 30 more would fit beside the two kept, 31 don't.
    const many = Object.fromEntries(Array.from({ length: 31 }, (_, i) => ['k' + i, i]));
    expect(await update(many)).toMatchObject(refused);
    guest.bridge.dispose();

    const fresh = start(store());
    expect(await load(fresh)).toMatchObject({ data: { volume: 0.4, name: 'Ada' }, revision: 2 });
    expect(await store(null, 'two').guestPreferences()).toMatchObject({ data: {} });
    expect(await AutosaveStore.deviceCount(window.indexedDB)).toBe(0);
    await expect(store('ada').guestPreferences()).rejects.toThrow();
    const preview = start(store(), {}, true);
    expect((await preview.request('loadPreferences', {})).ok).toBe(false);
    expect((await preview.request('capabilities', {})).result.canPreferencesLocally).toBe(false);
  });

  it('offers a guest save to each account until it leaves it there, and again once it changes', async () => {
    const guest = store();
    expect(await guest.offerTo('ada')).toBeNull();
    const saved = (await guest.guestRequest('save', first)) as { revision: string };
    expect(await guest.offerTo('ada')).toMatchObject({
      data: first.data,
      revision: saved.revision,
    });
    await guest.leave('ada', saved.revision);
    expect(await store().offerTo('ada')).toBeNull();
    expect(await store().offerTo('grace')).not.toBeNull();
    expect(await store('ada').offerTo('ada')).toBeNull();
    await guest.guestRequest('save', { ...next, expectedRevision: saved.revision });
    expect(await store().offerTo('ada')).toMatchObject({ data: next.data });
  });

  it('lets a device write complete when browser callbacks are delayed by a busy renderer', async () => {
    const guest = store();
    expect(await guest.available()).toBe(true);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const write = guest.guestRequest('save', first);
    await Promise.resolve();
    vi.advanceTimersByTime(30000);
    await expect(write).resolves.toMatchObject({ local: true });
    expect(await guest.guestRequest('loadSave', slot)).toMatchObject({ data: first.data });
  });

  it('commits only one concurrent edit of a single revision, including across player tabs', async () => {
    const a = store();
    const b = store();
    const writes = await Promise.allSettled([
      a.guestRequest('save', first),
      b.guestRequest('save', { ...first, requestKey: 'other' }),
    ]);
    expect(writes.filter((w) => w.status === 'fulfilled')).toHaveLength(1);
    expect(writes.find((w) => w.status === 'rejected')).toMatchObject({
      reason: { code: 'conflict' },
    });
    await expect(a.guestRequest('deleteSave', next)).rejects.toMatchObject({ code: 'conflict' });
    expect(await b.guestRequest('loadSave', slot)).toMatchObject({ data: first.data });
  });

  it('never promises local saving with blocked storage and still allows cloud writes', async () => {
    vi.spyOn(window.indexedDB, 'open').mockImplementation(() => {
      throw new DOMException('blocked', 'SecurityError');
    });
    const guest = start(store());
    expect((await guest.request('capabilities', {})).result.canAutosaveLocally).toBe(false);
    expect((await guest.request('save', first)).error.code).toBe('unavailable');
    const put = vi.fn(() => of(nextSave));
    const cloud = start(store('me'), { put });
    expect((await cloud.request('save', next)).result.revision).toBe(nextSave.revision);
  });
});

describe('revision-guarded cloud recovery', () => {
  it('keeps one pending update, isolates user, game and preview and deletes only the correct scopes', async () => {
    const a = store('me'),
      b = store('me', 'two'),
      preview = store('me', 'one', true),
      other = store('friend');
    expect(await a.stage(first)).toBeUndefined();
    expect(await a.stage({ ...next, requestKey: undefined })).toBeUndefined();
    const old = await a.stage(next);
    const recent = await a.stage({ ...next, requestKey: 'recent' });
    await a.forget(old!);
    expect((await a.pending())?.revision).toBe(recent);
    for (const remaining of [b, preview, other, store()])
      expect(await remaining.pending()).toBeUndefined();
    for (const entry of [b, preview, other]) await entry.stage(next);
    await forgetAutosaves('me', 'one');
    expect(await a.pending()).toBeUndefined();
    expect(await preview.pending()).toBeUndefined();
    expect(await b.pending()).toBeDefined();
    await forgetAutosaves('me');
    expect(await b.pending()).toBeUndefined();
    expect(await other.pending()).toBeDefined();
  });

  it('retries only after reading a matching revision, retaining the original body, then fetches authoritative data', async () => {
    const put = vi
      .fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 })))
      .mockReturnValueOnce(of(nextSave));
    const get = vi.fn().mockReturnValueOnce(of(initialSave)).mockReturnValueOnce(of(nextSave));
    const before = start(store('me'), { put });
    expect((await before.request('save', next)).error.code).toBe('unavailable');
    before.bridge.dispose();
    expect(await store('me').pending()).toBeDefined();
    const after = start(store('me'), { get, put });
    expect((await after.request('loadSave', slot)).result).toEqual(nextSave);
    expect(put).toHaveBeenCalledTimes(2);
    for (const [url, body, options] of put.mock.calls) {
      expect(url).toBe('/api/games/one/saves/autosave');
      expect(body).toEqual({ data: next.data, requestKey: next.requestKey });
      expect(options.headers.get('If-Match')).toBe(next.expectedRevision);
      expect(options.keepalive).toBe(true);
    }
    expect(await store('me').pending()).toBeUndefined();
  });

  it('retries a transient recovery failure on a second load without returning a stale checkpoint', async () => {
    await store('me').stage(next);
    const put = vi
      .fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(of(nextSave));
    const get = vi
      .fn()
      .mockReturnValueOnce(of(initialSave))
      .mockReturnValueOnce(of(initialSave))
      .mockReturnValueOnce(of(nextSave));
    const fresh = start(store('me'), { get, put });
    expect((await fresh.request('loadSave', slot)).error.code).toBe('unavailable');
    expect(await store('me').pending()).toBeDefined();
    expect((await fresh.request('loadSave', slot)).result).toEqual(nextSave);
    expect(put).toHaveBeenCalledTimes(2);
    expect(await store('me').pending()).toBeUndefined();
  });

  it('delivers the good save when nobody answers the interrupted write a second time', async () => {
    await store('me').stage(next);
    const put = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    const fresh = start(store('me'), { get: vi.fn().mockReturnValue(of(initialSave)), put });
    expect((await fresh.request('loadSave', slot)).error.code).toBe('unavailable');
    expect((await fresh.request('loadSave', slot)).result).toEqual(initialSave);
    expect(await store('me').pending()).toBeDefined();
  });

  it.each([400, 413, 500])(
    'never keeps the player from the good save when the server refuses the interrupted write with %i',
    async (status) => {
      await store('me').stage(next);
      const put = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({ status })));
      const get = vi.fn().mockReturnValue(of(initialSave));
      const fresh = start(store('me'), { get, put });
      expect((await fresh.request('loadSave', slot)).result).toEqual(initialSave);
      expect(await store('me').pending()).toBeUndefined();
      expect((await fresh.request('loadSave', slot)).result).toEqual(initialSave);
      expect(put).toHaveBeenCalledOnce();
    }
  );

  it('reads the winning server revision if another tab saves between verification and replay', async () => {
    await store('me').stage(next);
    const put = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({ status: 412 })));
    const winner = { ...nextSave, data: { level: 7 } };
    const get = vi.fn().mockReturnValueOnce(of(initialSave)).mockReturnValueOnce(of(winner));
    const fresh = start(store('me'), { get, put });
    expect((await fresh.request('loadSave', slot)).result).toEqual(winner);
    expect(get).toHaveBeenCalledTimes(2);
    expect(await store('me').pending()).toBeUndefined();
  });

  it('never replays after deletion or another save, and never replays into a changed account', async () => {
    const put = vi.fn();
    const get = vi
      .fn()
      .mockReturnValueOnce(
        throwError(() => new HttpErrorResponse({ status: 404, error: { code: 'save-not-found' } }))
      )
      .mockReturnValueOnce(of(nextSave));
    for (const current of [null, nextSave]) {
      await store('me').stage(next);
      const fresh = start(store('me'), { get, put });
      expect((await fresh.request('loadSave', slot)).result).toEqual(current);
      expect(await store('me').pending()).toBeUndefined();
      fresh.sameSession.mockReturnValue(false);
      expect((await fresh.request('save', next)).error.code).toBe('sign-in-required');
    }
    expect(put).not.toHaveBeenCalled();
  });

  it('keeps first writes conditional and avoids the keepalive limit on large payloads', async () => {
    const put = vi.fn().mockReturnValue(of(initialSave));
    const cloud = start(store('me'), { put });
    await cloud.request('save', { ...first, data: 'x'.repeat(64 * 1024) });
    expect(put.mock.calls[0][2].headers.get('If-None-Match')).toBe('*');
    expect(put.mock.calls[0][2].keepalive).toBe(false);
  });
});
