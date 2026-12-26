import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { of, Subject } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { describe, expect, it, vi } from 'vitest';
import {
  LaunchResponse,
  PlayerBridge,
  launchIdOf,
  saveError,
  parseLifecycle,
  parseRequest,
  prepareEmbedUrl,
} from './player-bridge';

const launch: LaunchResponse = {
  embedUrl: 'https://game.example.net/__launch#ticket=opaque-ticket',
  contentOrigin: 'https://game.example.net',
  bridgeNonce: '1234567890abcdef1234567890abcdef',
  expiresAt: '2030-01-01T00:00:00Z',
  canSave: true,
};

describe('save failure handling', () => {
  it.each([
    [409, 'save-write-conflict', 'unavailable'],
    [409, 'request-key-reused', 'request-key-reused'],
    [412, 'save-conflict', 'conflict'],
    [428, 'save-precondition-required', 'invalid-request'],
    [409, 'save-limit', 'quota-exceeded'],
    [413, 'save-too-large', 'too-large'],
  ] as const)('distinguishes %i %s', (status, code, expected) => {
    expect(saveError(new HttpErrorResponse({ status, error: { code } })).code).toBe(expected);
  });
});

describe('refused game requests', () => {
  const v2 = (method: string, payload: unknown) => ({
    protocol: 'ayrport.bridge',
    version: 2,
    type: 'request',
    id: 'r1',
    method,
    payload,
    nonce: launch.bridgeNonce,
  });
  const codeOf = (value: unknown) => {
    const parsed = parseRequest(value);
    return 'code' in parsed ? parsed.code : 'ok';
  };

  it('names the reason with the code the server would use', () => {
    expect(codeOf(v2('submitScore', { board: 'main', score: 10 }))).toBe('ok');
    expect(codeOf(v2('submitScore', { board: 'main', score: 1.5 }))).toBe('invalid-score');
    expect(codeOf(v2('submitScore', { board: 'main', score: 10, name: 'Ada' }))).toBe(
      'invalid-request'
    );
    expect(codeOf(v2('leaderboard', { board: 'main', limit: 10 }))).toBe('invalid-request');
    expect(codeOf(v2('leaderboard', { board: 'a b' }))).toBe('invalid-board');
    expect(codeOf(v2('leaderboard', {}))).toBe('invalid-request');
    expect(codeOf(v2('unlockAchievement', { achievement: 'a b' }))).toBe('invalid-achievement');
    expect(codeOf(v2('readRoom', { roomId: crypto.randomUUID(), after: -1 }))).toBe(
      'invalid-cursor'
    );
    expect(codeOf(v2('joinRoom', { roomId: 'lobby' }))).toBe('invalid-request');
    expect(
      codeOf(
        v2('sendMessage', {
          roomId: crypto.randomUUID(),
          requestId: 'm1',
          data: { text: 'x'.repeat(2049) },
        })
      )
    ).toBe('invalid-message');
    expect(codeOf(v2('updatePreferences', { patch: { 'bad key': 1 } }))).toBe(
      'invalid-preferences'
    );
    expect(codeOf(v2('teleport', {}))).toBe('unsupported-method');
    expect(codeOf({ ...v2('listSlots', {}), version: 1 })).toBe('invalid-request');
    expect(codeOf(v2('listSlots', []))).toBe('invalid-request');
    expect(codeOf(v2('loadSave', { slot: '../main' }))).toBe('invalid-request');
    expect(
      codeOf(v2('save', { slot: 'main', expectedRevision: null, data: 'x'.repeat(1_048_577) }))
    ).toBe('too-large');
  });
});

describe('player launch URL', () => {
  it('keeps the ticket on the game origin and adds only bridge routing values', () => {
    const url = prepareEmbedUrl(launch, 'https://app.example.com');
    expect(url.origin).toBe('https://game.example.net');
    expect(new URLSearchParams(url.hash.slice(1)).get('ticket')).toBe('opaque-ticket');
    expect(new URLSearchParams(url.hash.slice(1)).get('ayrport_origin')).toBe(
      'https://app.example.com'
    );
    expect(new URLSearchParams(url.hash.slice(1)).get('ayrport_nonce')).toBe(launch.bridgeNonce);
  });

  it('rejects same-origin and mismatched content hosts', () => {
    expect(() =>
      prepareEmbedUrl(
        { ...launch, contentOrigin: 'https://app.example.com' },
        'https://app.example.com'
      )
    ).toThrow();
    expect(() =>
      prepareEmbedUrl(
        { ...launch, embedUrl: 'https://evil.example/__launch#ticket=bad' },
        'https://app.example.com'
      )
    ).toThrow();
    expect(() =>
      prepareEmbedUrl(
        { ...launch, embedUrl: 'https://game.example.net/__launch' },
        'https://app.example.com'
      )
    ).toThrow();
  });

  it('accepts an isolated localhost subdomain for local game delivery', () => {
    const localLaunch = {
      ...launch,
      embedUrl: 'http://g-c395cf47.localhost:5084/__launch#ticket=opaque-ticket',
      contentOrigin: 'http://g-c395cf47.localhost:5084',
    };
    expect(prepareEmbedUrl(localLaunch, 'http://localhost:4200').origin).toBe(
      localLaunch.contentOrigin
    );
    expect(() =>
      prepareEmbedUrl(
        { ...localLaunch, contentOrigin: 'http://g-c395cf47.localhost.evil.test:5084' },
        'http://localhost:4200'
      )
    ).toThrow();
  });

  it('accepts local same-site lvh.me subdomains while rejecting lookalikes', () => {
    const localLaunch = {
      ...launch,
      embedUrl: 'http://g-c395cf47.games.lvh.me:5084/__launch#ticket=opaque-ticket',
      contentOrigin: 'http://g-c395cf47.games.lvh.me:5084',
    };
    expect(prepareEmbedUrl(localLaunch, 'http://app.lvh.me:4200').origin).toBe(
      localLaunch.contentOrigin
    );
    expect(() =>
      prepareEmbedUrl(
        { ...localLaunch, contentOrigin: 'http://g-c395cf47.games.lvh.me.evil.test:5084' },
        'http://app.lvh.me:4200'
      )
    ).toThrow();
  });
});

describe('parent bridge', () => {
  it.each([
    [true, true],
    [false, false],
    [true, false],
  ])(
    'exposes and enforces preferences capability for launch=%s currentAuth=%s',
    async (launchAccess, currentAccess) => {
      const replies: Record<string, unknown>[] = [];
      const child = { postMessage: (data: Record<string, unknown>) => replies.push(data) };
      let listener: ((event: MessageEvent) => void) | undefined;
      const appWindow = {
        location: { origin: 'https://app.example' },
        addEventListener: (_type: string, callback: (event: MessageEvent) => void) => {
          listener = callback;
        },
        removeEventListener: () => {
          listener = undefined;
        },
      } as unknown as Window;
      const post = vi.fn(() => of({ data: { muted: true }, revision: 1, updatedAt: 'now' }));
      const bridge = new PlayerBridge(
        { contentWindow: child } as unknown as HTMLIFrameElement,
        appWindow,
        { post } as unknown as HttpClient,
        'host-selected-game',
        { ...launch, canSave: launchAccess },
        () => currentAccess
      );
      const emit = (method: string, payload: unknown, origin = launch.contentOrigin) =>
        listener?.(
          new MessageEvent('message', {
            source: child as unknown as Window,
            origin,
            data: {
              protocol: 'ayrport.bridge',
              version: 2,
              type: 'request',
              id: method,
              method,
              payload,
              nonce: launch.bridgeNonce,
            },
          })
        );
      emit('capabilities', {});
      await vi.waitFor(() => expect(replies).toHaveLength(1));
      expect(replies[0]).toMatchObject({
        ok: true,
        result: { canPreferences: launchAccess && currentAccess },
      });
      emit('updatePreferences', { patch: { muted: true } }, 'https://evil.example');
      emit('updatePreferences', { patch: { muted: true }, subject: 'victim' });
      expect(post).not.toHaveBeenCalled();
      // A refused request is answered at once, with the code the server would give.
      expect(replies).toHaveLength(2);
      expect(replies[1]).toMatchObject({ ok: false, error: { code: 'invalid-request' } });
      emit('updatePreferences', { patch: { muted: true } });
      await vi.waitFor(() => expect(replies).toHaveLength(3));
      if (launchAccess && currentAccess) {
        expect(post).toHaveBeenCalledWith(
          '/api/games/host-selected-game/services',
          { method: 'updatePreferences', payload: { patch: { muted: true } } },
          inlineErrors()
        );
        expect(replies[2]).toMatchObject({ ok: true, result: { revision: 1 } });
      } else {
        expect(post).not.toHaveBeenCalled();
        expect(replies[2]).toMatchObject({ ok: false, error: { code: 'sign-in-required' } });
      }
      bridge.dispose();
    }
  );

  it('tells the page about a first unlock, by the name the server answered', async () => {
    const replies: Record<string, unknown>[] = [];
    const child = { postMessage: (data: Record<string, unknown>) => replies.push(data) };
    let listener: ((event: MessageEvent) => void) | undefined;
    const appWindow = {
      location: { origin: 'https://app.example' },
      addEventListener: (_type: string, callback: (event: MessageEvent) => void) => {
        listener = callback;
      },
      removeEventListener: () => {
        listener = undefined;
      },
    } as unknown as Window;
    const answers = [
      { id: 'first_win', name: 'First win', unlockedAt: 'then', newlyUnlocked: true },
      { id: 'first_win', name: 'First win', unlockedAt: 'then', newlyUnlocked: false },
    ];
    const post = vi.fn(() => of(answers.shift()));
    const unlocked: { id: string; name: string }[] = [];
    const bridge = new PlayerBridge(
      { contentWindow: child } as unknown as HTMLIFrameElement,
      appWindow,
      { post } as unknown as HttpClient,
      'game',
      launch,
      () => true,
      false,
      { achievementUnlocked: (achievement) => unlocked.push(achievement) }
    );
    const emit = (id: string) =>
      listener?.(
        new MessageEvent('message', {
          source: child as unknown as Window,
          origin: launch.contentOrigin,
          data: {
            protocol: 'ayrport.bridge',
            version: 2,
            type: 'request',
            id,
            method: 'unlockAchievement',
            payload: { achievement: 'first_win' },
            nonce: launch.bridgeNonce,
          },
        })
      );
    emit('one');
    await vi.waitFor(() => expect(replies).toHaveLength(1));
    emit('two');
    await vi.waitFor(() => expect(replies).toHaveLength(2));
    expect(unlocked).toEqual([{ id: 'first_win', name: 'First win' }]);
    expect(replies[1]).toMatchObject({ ok: true, result: { newlyUnlocked: false } });
    bridge.dispose();
  });

  it('ignores wrong sources, origins, nonces and methods before responding', async () => {
    const replies: { data: Record<string, unknown>; origin: string }[] = [];
    const child = {
      postMessage: (data: Record<string, unknown>, origin: string) =>
        replies.push({ data, origin }),
    };
    let listener: ((event: MessageEvent) => void) | undefined;
    const appWindow = {
      addEventListener: (_type: string, callback: (event: MessageEvent) => void) => {
        listener = callback;
      },
      removeEventListener: () => {
        listener = undefined;
      },
    } as unknown as Window;
    const bridge = new PlayerBridge(
      { contentWindow: child } as unknown as HTMLIFrameElement,
      appWindow,
      {} as HttpClient,
      'c395cf47-498f-48db-b5ff-e55087c06946',
      launch,
      () => true
    );
    const request = {
      protocol: 'ayrport.bridge',
      version: 2,
      type: 'request',
      id: 'r1',
      method: 'capabilities',
      payload: {},
      nonce: launch.bridgeNonce,
    };
    const emit = (source: unknown, origin: string, data: unknown) =>
      listener?.(new MessageEvent('message', { source: source as Window, origin, data }));
    emit({}, launch.contentOrigin, request);
    emit(child, 'https://evil.example', request);
    emit(child, launch.contentOrigin, { ...request, nonce: 'wrong' });
    emit(child, launch.contentOrigin, { ...request, id: '../r1', method: 'save' });
    expect(replies).toHaveLength(0);
    emit(child, launch.contentOrigin, { ...request, method: 'getToken' });
    expect(replies.pop()?.data).toMatchObject({
      ok: false,
      id: 'r1',
      error: { code: 'unsupported-method' },
    });
    emit(child, launch.contentOrigin, { ...request, method: 'save', nonce: 'wrong' });
    expect(replies).toHaveLength(0);
    emit(child, launch.contentOrigin, { ...request, method: 'save' });
    expect(replies.pop()?.data).toMatchObject({ ok: false, error: { code: 'invalid-request' } });
    emit(child, launch.contentOrigin, {
      ...request,
      method: 'save',
      payload: {
        slot: 'main',
        expectedRevision: null,
        data: '🌊'.repeat(270_000),
      },
    });
    expect(replies.pop()?.data).toMatchObject({ ok: false, error: { code: 'too-large' } });
    emit(child, launch.contentOrigin, request);
    await vi.waitFor(() => expect(replies).toHaveLength(1));
    expect(replies[0].origin).toBe(launch.contentOrigin);
    expect(replies[0].data).toMatchObject({
      protocol: 'ayrport.bridge',
      version: 2,
      type: 'response',
      id: 'r1',
      nonce: launch.bridgeNonce,
      ok: true,
    });
    bridge.dispose();
  });

  it('marks publisher-preview save calls for server-side preview authorization', async () => {
    const urls: string[] = [];
    const child = { postMessage: () => undefined };
    let listener: ((event: MessageEvent) => void) | undefined;
    const appWindow = {
      addEventListener: (_type: string, callback: (event: MessageEvent) => void) => {
        listener = callback;
      },
      removeEventListener: () => {
        listener = undefined;
      },
    } as unknown as Window;
    const http = {
      get: (url: string) => {
        urls.push(url);
        return of(null);
      },
    } as unknown as HttpClient;
    const gameId = 'c395cf47-498f-48db-b5ff-e55087c06946';
    const bridge = new PlayerBridge(
      { contentWindow: child } as unknown as HTMLIFrameElement,
      appWindow,
      http,
      gameId,
      launch,
      () => true,
      true
    );
    listener?.(
      new MessageEvent('message', {
        source: child as unknown as Window,
        origin: launch.contentOrigin,
        data: {
          protocol: 'ayrport.bridge',
          version: 2,
          type: 'request',
          id: 'r1',
          method: 'loadSave',
          payload: { slot: 'main' },
          nonce: launch.bridgeNonce,
        },
      })
    );
    await vi.waitFor(() => expect(urls).toEqual([`/api/games/${gameId}/saves/main?preview=true`]));
    bridge.dispose();
  });

  it("passes the game's loading progress up only, then ready once, and never answers them", () => {
    const replies: unknown[] = [];
    const child = { postMessage: (data: unknown) => replies.push(data) };
    let listener: ((event: MessageEvent) => void) | undefined;
    const appWindow = {
      addEventListener: (_type: string, callback: (event: MessageEvent) => void) => {
        listener = callback;
      },
      removeEventListener: () => {
        listener = undefined;
      },
    } as unknown as Window;
    const seen: string[] = [];
    const bridge = new PlayerBridge(
      { contentWindow: child } as unknown as HTMLIFrameElement,
      appWindow,
      {} as HttpClient,
      'c395cf47-498f-48db-b5ff-e55087c06946',
      launch,
      () => false,
      false,
      {
        loadingProgress: (fraction) => seen.push(`loading ${fraction}`),
        ready: () => seen.push('ready'),
      }
    );
    const emit = (
      data: Record<string, unknown>,
      source: unknown = child,
      origin = launch.contentOrigin
    ) =>
      listener?.(
        new MessageEvent('message', {
          source: source as Window,
          origin,
          data: {
            protocol: 'ayrport.bridge',
            version: 2,
            type: 'lifecycle',
            nonce: launch.bridgeNonce,
            ...data,
          },
        })
      );
    emit({ event: 'loading', progress: 0.5 }, {});
    emit({ event: 'loading', progress: 0.5 }, child, 'https://evil.example');
    emit({ event: 'loading', progress: 0.5, nonce: 'wrong' });
    emit({ event: 'loading', progress: 0.5, version: 1 });
    expect(seen).toEqual([]);
    emit({ event: 'loading', progress: 0.25 });
    emit({ event: 'loading', progress: 0.5 });
    emit({ event: 'loading', progress: 0.4 });
    emit({ event: 'loading', progress: 0.5 });
    emit({ event: 'ready' });
    emit({ event: 'ready' });
    emit({ event: 'loading', progress: 0.9 });
    expect(seen).toEqual(['loading 0.25', 'loading 0.5', 'ready']);
    expect(replies).toEqual([]);
    bridge.dispose();
    emit({ event: 'ready' });
    expect(seen).toHaveLength(3);
  });
});

describe('lifecycle signals', () => {
  const nonce = launch.bridgeNonce;
  const base = { protocol: 'ayrport.bridge', version: 2, type: 'lifecycle', nonce };
  const failed = {
    ...base,
    event: 'error',
    errorType: 'TypeError',
    file: 'game.js',
    line: 12,
    column: 4,
  };

  it('accepts exactly the lifecycle signals the SDK sends', () => {
    expect(parseLifecycle({ ...base, event: 'gameletWon', slug: 'level-2' }, nonce)).toEqual({
      event: 'gameletWon',
      slug: 'level-2',
    });
    expect(parseLifecycle({ ...base, event: 'ready' }, nonce)).toEqual({ event: 'ready' });
    expect(parseLifecycle(failed, nonce)).toEqual({
      event: 'error',
      error: { type: 'TypeError', file: 'game.js', line: 12, column: 4 },
    });
    expect(parseLifecycle({ ...base, event: 'loading', progress: 0 }, nonce)).toEqual({
      event: 'loading',
      progress: 0,
    });
    expect(parseLifecycle({ ...base, event: 'loading', progress: 1 }, nonce)).toEqual({
      event: 'loading',
      progress: 1,
    });
  });

  it.each([
    ['another nonce', { ...base, nonce: 'x'.repeat(32), event: 'ready' }],
    ['another version', { ...base, version: 1, event: 'ready' }],
    ['a request', { ...base, type: 'request', event: 'ready' }],
    ['oversized gamelet slug', { ...base, event: 'gameletWon', slug: 'a'.repeat(65) }],
    ['invalid gamelet path', { ...base, event: 'gameletWon', slug: '../../slot' }],
    ['invalid gamelet case', { ...base, event: 'gameletWon', slug: 'Arc' }],
    ['invalid gamelet words', { ...base, event: 'gameletWon', slug: 'arc--2' }],
    [
      'untrusted gamelet reward',
      { ...base, event: 'gameletWon', slug: 'level', achievementId: 'award' },
    ],
    ['an error with its text', { ...failed, message: 'the password' }],
    ['an error nowhere', { ...failed, file: '' }],
    ['an error on half a line', { ...failed, line: 1.5 }],
    ['an error in a huge column', { ...failed, column: 3_000_000_000 }],
    ['an error of a long type', { ...failed, errorType: 'E'.repeat(41) }],
    ['an unknown event', { ...base, event: 'paused' }],
    ['extra fields', { ...base, event: 'ready', progress: 1 }],
    ['progress above 1', { ...base, event: 'loading', progress: 1.5 }],
    ['negative progress', { ...base, event: 'loading', progress: -0.1 }],
    ['progress as text', { ...base, event: 'loading', progress: '0.5' }],
    ['NaN progress', { ...base, event: 'loading', progress: Number.NaN }],
    ['no progress', { ...base, event: 'loading' }],
    ['loading with extras', { ...base, event: 'loading', progress: 0.5, label: 'x' }],
    ['not an object', 'ready'],
    ['an array', [base]],
    ['null', null],
  ])('ignores %s', (_name, value) => {
    expect(parseLifecycle(value, nonce)).toBeNull();
  });
});

describe('launch ID', () => {
  it("comes from the launch origin's g-l label", () => {
    expect(
      launchIdOf({
        ...launch,
        contentOrigin: 'https://g-lc395cf47498f48dbb5ffe55087c06946.games.example.net',
      })
    ).toBe('c395cf47-498f-48db-b5ff-e55087c06946');
    expect(
      launchIdOf({
        ...launch,
        contentOrigin: 'http://g-l0123456789abcdef0123456789abcdef.ayrport.localhost:8080',
      })
    ).toBe('01234567-89ab-cdef-0123-456789abcdef');
    expect(launchIdOf(launch)).toBeNull();
    expect(launchIdOf({ ...launch, contentOrigin: 'https://g-labc.games.example.net' })).toBeNull();
  });
});

describe('gamelets in the full player', () => {
  const origin = 'https://g-lc395cf47498f48dbb5ffe55087c06946.games.example.net';
  const won = {
    protocol: 'ayrport.bridge',
    version: 2,
    type: 'lifecycle',
    nonce: launch.bridgeNonce,
    event: 'gameletWon',
    slug: 'try-1',
  };
  function player({ preview = false, canSave = true, same = true, contentOrigin = origin } = {}) {
    const receipt = new Subject<{ completed: boolean }>();
    const post = vi.fn(() => receipt.asObservable());
    const child = { postMessage: vi.fn() } as unknown as Window;
    const session = vi.fn(() => same);
    const bridge = new PlayerBridge(
      { contentWindow: child } as HTMLIFrameElement,
      window,
      { post } as unknown as HttpClient,
      'first-game',
      { ...launch, contentOrigin, canSave },
      session,
      preview
    );
    function send(
      data: Record<string, unknown> = won,
      source: Window = child,
      sender = contentOrigin
    ) {
      window.dispatchEvent(new MessageEvent('message', { source, origin: sender, data }));
    }
    return { post, bridge, child, send, session, receipt };
  }

  it.each([
    { preview: true },
    { canSave: false },
    { same: false },
    { contentOrigin: launch.contentOrigin },
  ])('ignores an ineligible launch %o', (opts) => {
    const { send, post, bridge } = player(opts);
    send();
    expect(post).not.toHaveBeenCalled();
    bridge.dispose();
  });

  it('accepts a verified win after readiness, at most once, only from this viewer and frame', () => {
    const { post, send, child, bridge, receipt, session } = player();
    send({ ...won, nonce: 'stale' });
    send(won, window);
    send(won, child, 'https://other.example.net');
    expect(post).not.toHaveBeenCalled();
    send({
      protocol: won.protocol,
      version: 2,
      type: 'lifecycle',
      nonce: won.nonce,
      event: 'ready',
    });
    send();
    send();
    expect(post).toHaveBeenCalledExactlyOnceWith(
      '/api/games/first-game/launches/c395cf47-498f-48db-b5ff-e55087c06946/gamelets/try-1/complete',
      { outcome: 'won' },
      { ...inlineErrors(), keepalive: true }
    );
    session.mockReturnValue(false);
    send({ ...won, slug: 'try-2' });
    receipt.next({ completed: true });
    receipt.complete();
    expect(child.postMessage).not.toHaveBeenCalled();
    bridge.dispose();
    session.mockReturnValue(true);
    send({ ...won, slug: 'try-2' });
    expect(post).toHaveBeenCalledTimes(1);
  });

  it('does not require optional ready reporting and can retry a refused win', () => {
    const { post, send, bridge, receipt } = player();
    send();
    receipt.error(new Error('unavailable'));
    send();
    expect(post).toHaveBeenCalledTimes(2);
    bridge.dispose();
  });
});
