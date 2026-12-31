import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { GameCard } from './explore-card';
import { canStartAhead, CHANNEL, GameletLaunchService, warmCount } from './gamelet-launch';

const card = {
  kind: 'game',
  mode: 'challenge' as const,
  gameId: 'orbit',
  gameletId: 'stars',
  revisionId: 'revision',
} as GameCard;
const ticket = {
  entry: 'project',
  mode: 'challenge' as const,
  launchId: 'launch',
  packageBytes: 5,
  contentOrigin: 'https://game.example.test',
  embedUrl: 'https://game.example.test/__gamelet#ticket=temporary',
  bridgeNonce: 'test_nonce_0123456789',
  expiresAt: new Date(Date.now() + 60000).toISOString(),
};
const path = '/api/games/orbit/gamelets/stars/launch';

function setup(start = false) {
  const pool = TestBed.inject(GameletLaunchService);
  const mount = document.body.appendChild(document.createElement('div'));
  const http = TestBed.inject(HttpTestingController);
  vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
  pool.prepare([card], 'pilot', undefined, start);
  const frame = document.querySelector('iframe')!;
  const child = { location: { replace: vi.fn() }, postMessage: vi.fn() };
  Object.defineProperty(frame, 'contentWindow', { value: child });
  const say = (
    event: string,
    payload = {},
    nonce = ticket.bridgeNonce,
    source: unknown = child
  ) => {
    const message = new MessageEvent('message', {
      origin: ticket.contentOrigin,
      data: { type: CHANNEL, event, nonce, payload },
    });
    Object.defineProperty(message, 'source', { value: source });
    window.dispatchEvent(message);
  };
  const warm = (nonce: string, bytes: ArrayBuffer, source?: unknown) =>
    say('warmed', { bytes }, nonce, source);
  return { pool, mount, http, frame, child, say, warm, launch: http.expectOne(path) };
}

describe('adaptive gamelet prefetch', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    // jsdom has no moves that keep a frame alive. This one gives a frame a new window instead, except for a mocked one.
    Object.defineProperty(Element.prototype, 'moveBefore', {
      configurable: true,
      value: Element.prototype.insertBefore,
    });
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    document.body.replaceChildren();
    delete (Element.prototype as { moveBefore?: unknown }).moveBefore;
    TestBed.inject(HttpTestingController).verify();
  });

  it('never requests data on offline, constrained or low-memory devices', () => {
    expect(warmCount({})).toBe(2);
    expect(warmCount({ onLine: false })).toBe(0);
    expect(warmCount({ deviceMemory: 1 })).toBe(0);
    expect(
      warmCount({ connection: Object.assign(new EventTarget(), { effectiveType: 'slow-2g' }) })
    ).toBe(0);
  });

  it('prepares challenges only: any other preview is a page that starts on its card', () => {
    const pool = TestBed.inject(GameletLaunchService);
    pool.prepare(
      [
        { ...card, mode: 'clip' },
        { ...card, mode: null },
      ],
      'pilot'
    );
    TestBed.inject(HttpTestingController).expectNone(path);
  });

  it('cancels a pending ticket on suspension or account change', () => {
    const { pool, frame, launch } = setup();
    pool.prepare([], null);
    expect(launch.cancelled).toBe(true);
    expect(frame.isConnected).toBe(false);
  });

  it('only promotes an in-flight package matching the original source and nonce', () => {
    const { pool, mount, frame, http, child, warm, launch } = setup();
    launch.flush(ticket);
    expect(child.location.replace.mock.calls[0][0]).toContain('ayrport_prefetch=1');
    const receive = vi.fn();
    pool.launch(card, 'pilot', false, mount).subscribe(receive);
    warm('wrong', new ArrayBuffer(5));
    warm(ticket.bridgeNonce, new ArrayBuffer(5), window);
    expect(receive).not.toHaveBeenCalled();
    const bytes = new ArrayBuffer(5);
    warm(ticket.bridgeNonce, bytes);
    expect(receive).toHaveBeenCalledWith(expect.objectContaining({ frame, promoted: true, bytes }));
    http.expectNone(path);
  });

  it('drops oversized packages without fetching and reacquires expired tickets', () => {
    const { pool, mount, frame, http, child, launch } = setup();
    launch.flush({
      ...ticket,
      packageBytes: 21 * 1024 * 1024,
      expiresAt: new Date(0).toISOString(),
    });
    expect(child.location.replace).not.toHaveBeenCalled();
    const current = pool.launch(card, 'pilot', false, mount).subscribe();
    const replacement = http.expectOne(path);
    expect(frame.isConnected).toBe(false);
    current.unsubscribe();
    expect(replacement.cancelled).toBe(true);
  });

  it('never promotes a malformed package and falls back to a normal launch', () => {
    const { pool, mount, frame, http, warm, launch } = setup();
    launch.flush(ticket);
    warm(ticket.bridgeNonce, new ArrayBuffer(6));
    expect(frame.isConnected).toBe(false);
    const current = pool.launch(card, 'pilot', false, mount).subscribe();
    http.expectOne(path);
    current.unsubscribe();
  });

  it('starts the next game paused and rendered, and hides it only once it answers', () => {
    const { frame, child, say, warm, launch, http } = setup(true);
    launch.flush(ticket);
    const bytes = new ArrayBuffer(5);
    warm(ticket.bridgeNonce, bytes);
    const sent = (event: string) =>
      child.postMessage.mock.calls.filter(([message]) => message.event === event);
    expect(sent('activate')).toHaveLength(1);
    say('package');
    expect(sent('package')[0]).toEqual([
      expect.objectContaining({ payload: { bytes } }),
      ticket.contentOrigin,
      [bytes],
    ]);
    frame.dispatchEvent(new Event('load'));
    expect(sent('initialize')[0][0].payload).toMatchObject({ paused: true, muted: true });
    say('ready');
    expect(frame.className).toContain('opacity-0');
    expect(frame.className).not.toContain('invisible');
    expect(frame.parentElement!.inert).toBe(true);
    say('audioState', { state: 'muted' });
    expect(frame.className).toContain('invisible');
    http.expectNone(path);
  });

  it('hands a started game to its card with what it said, long after its ticket', () => {
    vi.useFakeTimers();
    const { pool, mount, frame, say, warm, launch, http } = setup(true);
    launch.flush(ticket);
    warm(ticket.bridgeNonce, new ArrayBuffer(5));
    for (const event of ['ready', 'started', 'completed', 'audioState']) say(event);
    vi.advanceTimersByTime(300000);
    const receive = vi.fn();
    pool.launch(card, 'pilot', false, mount).subscribe(receive);
    expect(receive.mock.calls[0][0].received.map(({ event }: { event: string }) => event)).toEqual([
      'ready',
      'started',
      'audioState',
    ]);
    expect(mount.contains(frame)).toBe(true);
    expect(frame.className).not.toContain('invisible');
    http.expectNone(path);
  });

  it('gives up on a game that fails out of sight, and starts it anew on its card', () => {
    const { pool, mount, frame, say, warm, launch, http } = setup(true);
    launch.flush(ticket);
    warm(ticket.bridgeNonce, new ArrayBuffer(5));
    say('error');
    expect(frame.isConnected).toBe(false);
    const current = pool.launch(card, 'pilot', false, mount).subscribe();
    http.expectOne(path);
    current.unsubscribe();
  });

  it('starts a game ahead only where there is room for two', () => {
    const phone = { deviceMemory: 8, hardwareConcurrency: 8 };
    expect(canStartAhead(phone, true)).toBe(true);
    expect(canStartAhead({ ...phone, deviceMemory: 4 }, true)).toBe(false);
    expect(canStartAhead({ ...phone, deviceMemory: 4 }, false)).toBe(true);
    expect(canStartAhead({ hardwareConcurrency: 8 }, false)).toBe(false);
  });
});
