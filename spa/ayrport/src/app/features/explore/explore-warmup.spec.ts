import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { ExploreWarmup, feedWarmCount, FIRST_PAGE } from './explore-warmup';
import { FeedChoice } from './feed-choice';
import { GameletLaunchService, MAX_AGE } from './gamelet-launch';

function setup(mixed = false) {
  const auth = new StubAuthProvider();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideStubAuth(auth),
      provideTestInstance(mixed ? { kinds: ['game', 'story'], storyExcerpts: true } : {}),
      ExploreWarmup,
    ],
  });
  const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
  const http = TestBed.inject(HttpTestingController);
  const warmup = TestBed.inject(ExploreWarmup);
  warmup.navigate(mixed ? '/' : '/games');
  TestBed.tick();
  return {
    auth,
    hidden,
    http,
    warmup,
    feed: http.expectOne(FIRST_PAGE),
  };
}

describe('Explore prefetch budget', () => {
  it('spends less on small devices, and nothing where the person pays for what they load', () => {
    const connection = (type: object) => Object.assign(new EventTarget(), type);
    expect(feedWarmCount({})).toBe(2);
    expect(feedWarmCount({ deviceMemory: 2 })).toBe(1);
    expect(feedWarmCount({ connection: connection({ metered: true }) })).toBe(0);
    expect(feedWarmCount({ connection: connection({ type: 'cellular' }) })).toBe(1);
  });
});

describe('Explore preparation on Home and Games', () => {
  afterEach(() => {
    localStorage.clear();
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  it('never launches a queued story', () => {
    const { http, warmup, feed } = setup(true);
    const cover = { public: true, renditions: { full: { url: '/cover.webp' } } };
    const first = { kind: 'story', entry: 'excerpt', gameletId: 'ok', cover };
    feed.flush({ items: [first], nextCursor: null });
    http.expectNone((r) => r.url.endsWith('/launch'));
    warmup.take()?.subscribe();
  });

  it('respects the publisher delivery cutoff without removing the playable card', () => {
    const { http, warmup, feed } = setup(true);
    const cover = { public: true, renditions: { full: { url: '/project.webp' } } };
    const first = {
      kind: 'game',
      entry: 'project',
      gameletId: 'direct',
      warmupAllowed: false,
      cover,
    };
    const normal = { ...first, gameletId: 'other', warmupAllowed: true };
    const prepare = vi.spyOn(TestBed.inject(GameletLaunchService), 'prepare');
    const page = { items: [first, normal], nextCursor: null };
    feed.flush(page);
    expect(prepare).not.toHaveBeenCalled();
    http.expectNone((r) => r.url.endsWith('/launch'));
    const receive = vi.fn();
    warmup.take()?.subscribe(receive);
    expect(receive).toHaveBeenCalledWith(page);
  });

  it('gets the first game ready behind the cards before it, and takes the choice of kinds into account', () => {
    const { http, warmup, feed } = setup(true);
    Object.assign(document.body, { moveBefore: () => undefined });
    try {
      const prepare = vi.spyOn(TestBed.inject(GameletLaunchService), 'prepare').mockReturnValue();
      const poem = { kind: 'poem', gameId: 'tides', gameletId: null, cover: null };
      const [moon, sun] = ['moon', 'sun'].map((id) => ({ ...poem, kind: 'game', gameletId: id }));
      feed.flush({ items: [poem, moon, sun], nextCursor: null });
      expect(prepare).toHaveBeenCalledExactlyOnceWith([moon], null);
    } finally {
      Reflect.deleteProperty(document.body, 'moveBefore');
    }
    TestBed.inject(FeedChoice).show('game', false);
    expect(warmup.take()).toBeNull();
    warmup.navigate('/');
    http.expectOne(FIRST_PAGE + '&kinds=story');
  });

  it('preserves a pending shuffle across filters and cancels on leaving for another page', () => {
    const { warmup, feed, http } = setup();
    warmup.navigate('/games?q=moon');
    http.expectNone(FIRST_PAGE);
    expect(feed.cancelled).toBe(false);
    warmup.navigate('/games/moon/play');
    expect(feed.cancelled).toBe(true);
    expect(warmup.take()).toBeNull();
  });

  it('drops hidden work, then keeps only a new shuffle for the new viewer', () => {
    const { auth, warmup, feed, http, hidden } = setup();
    hidden.mockReturnValue(true);
    document.dispatchEvent(new Event('visibilitychange'));
    expect(feed.cancelled).toBe(true);
    hidden.mockReturnValue(false);
    document.dispatchEvent(new Event('visibilitychange'));
    const second = http.expectOne(FIRST_PAGE);
    auth.signIn();
    TestBed.tick();
    expect(second.cancelled).toBe(true);
    const current = http.expectOne(FIRST_PAGE);
    const receive = vi.fn();
    warmup.take()!.subscribe(receive);
    current.flush({ items: [], nextCursor: 'new' });
    expect(receive).toHaveBeenCalledWith({ items: [], nextCursor: 'new' });
    expect(warmup.take()).toBeNull();
  });

  it('checks expiration even when background timers have been throttled', () => {
    const { feed, warmup } = setup();
    feed.flush({ items: [], nextCursor: null });
    vi.spyOn(Date, 'now').mockReturnValue(Date.now() + MAX_AGE + 1);
    expect(warmup.take()).toBeNull();
  });
});
