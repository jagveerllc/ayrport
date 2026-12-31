import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { ExploreWarmup, FIRST_PAGE, MAX_AGE } from './explore-warmup';
import { PreviewLaunchService } from './preview-launch';

function setup() {
  const auth = new StubAuthProvider();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideStubAuth(auth),
      provideTestInstance(),
      ExploreWarmup,
    ],
  });
  const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
  const http = TestBed.inject(HttpTestingController);
  const warmup = TestBed.inject(ExploreWarmup);
  warmup.navigate('/artifacts');
  TestBed.tick();
  return {
    auth,
    hidden,
    http,
    warmup,
    feed: http.expectOne(FIRST_PAGE),
  };
}

describe('Explore preparation on the list of titles', () => {
  afterEach(() => {
    localStorage.clear();
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  it('respects the publisher delivery cutoff without removing the playable card', () => {
    const { http, warmup, feed } = setup();
    const cover = { public: true, renditions: { full: { url: '/project.webp' } } };
    const first = { workId: 'tides', preview: 'direct', warmupAllowed: false, cover };
    const normal = { ...first, preview: 'other', warmupAllowed: true };
    const prepare = vi.spyOn(TestBed.inject(PreviewLaunchService), 'prepare');
    const page = { items: [first, normal], nextCursor: null };
    feed.flush(page);
    expect(prepare).not.toHaveBeenCalled();
    http.expectNone((r) => r.url.endsWith('/launch'));
    const receive = vi.fn();
    warmup.take()?.subscribe(receive);
    expect(receive).toHaveBeenCalledWith(page);
  });

  it('asks for nothing of a card that waits for the person', () => {
    const { feed } = setup();
    const prepare = vi.spyOn(TestBed.inject(PreviewLaunchService), 'prepare');
    const card = { workId: 'tides', preview: 'moon', requiresAcknowledgement: true };
    feed.flush({ items: [card], nextCursor: null });
    expect(prepare).not.toHaveBeenCalled();
    TestBed.inject(ExploreWarmup).discard();
  });

  it('only warms the first preview', () => {
    const { http, warmup, feed } = setup();
    Object.assign(document.body, { moveBefore: () => undefined });
    try {
      const prepare = vi.spyOn(TestBed.inject(PreviewLaunchService), 'prepare').mockReturnValue();
      const [moon, sun] = ['moon', 'sun'].map((id) => ({
        workId: 'tides',
        preview: id,
        cover: null,
      }));
      feed.flush({ items: [moon, sun], nextCursor: null });
      expect(prepare).toHaveBeenCalledExactlyOnceWith(moon, null);
    } finally {
      Reflect.deleteProperty(document.body, 'moveBefore');
    }
    warmup.take()?.subscribe();
  });

  it('preserves a pending shuffle across filters and cancels on leaving for another page', () => {
    const { warmup, feed, http } = setup();
    warmup.navigate('/artifacts?q=moon');
    http.expectNone(FIRST_PAGE);
    expect(feed.cancelled).toBe(false);
    warmup.navigate('/artifacts/moon/open');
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
