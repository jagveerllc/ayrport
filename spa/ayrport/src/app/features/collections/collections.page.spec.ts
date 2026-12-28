import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { provideTestApp, StubAuthProvider } from '@jagveerllc/platform/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { CollectionsPage } from './collections.page';
import { testCard, testWork } from './collections.testing';

describe('CollectionsPage', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  async function open(url: string, auth = new StubAuthProvider()) {
    TestBed.configureTestingModule({
      providers: [
        provideTestApp({ auth }),
        provideRouter([{ path: 'collections', component: CollectionsPage }]),
        provideTestInstance({ kinds: ['game', 'poem'] }),
      ],
    });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    const http = TestBed.inject(HttpTestingController);
    const settle = async () => {
      await new Promise((resolve) => setTimeout(resolve));
      await harness.fixture.whenStable();
      harness.detectChanges();
    };
    const element = harness.routeNativeElement!;
    const answer = async (ids: string[], more = {}) => {
      const request = http.expectOne((r) => r.url === '/api/collections');
      request.flush({
        items: ids.map((id) => testCard(id)),
        nextCursor: null,
        total: ids.length,
        colors: ['red', 'blue'],
        ...more,
      });
      await settle();
      return Object.fromEntries(
        request.request.params.keys().map((key) => [key, request.request.params.get(key)])
      );
    };
    const link = (name: string) =>
      [...element.querySelectorAll('a')].find((a) => a.textContent.trim() === name)!;
    return { element, http, settle, answer, link };
  }

  const names = (element: HTMLElement) =>
    [...element.querySelectorAll('app-collection-card h3')].map((h) => h.textContent.trim());

  it('is a grid of everybody’s collections, the first one large', async () => {
    const { element, answer } = await open('/collections');
    expect(await answer(['1', '2', '3'], { total: 240 })).toEqual({});
    expect(names(element)).toEqual(['Collection 1', 'Collection 2', 'Collection 3']);
    expect(element.querySelectorAll('.collection-tiles > .lead')).toHaveLength(1);
    expect(element.querySelector('[role="status"]')!.textContent).toContain('240 collections');
    // What belongs to somebody shows once they signed in.
    expect(element.textContent).not.toContain('Yours');
  });

  it('asks for what is in the address, and offers the colors that find something', async () => {
    const { element, answer, link } = await open('/collections?q=sea&kind=poem&color=blue&add=');
    expect(await answer(['1', '2', '3'])).toEqual({ q: 'sea', kind: 'poem', color: 'blue' });
    expect(element.querySelector('.lead')).toBeNull();
    const swatches = [...element.querySelectorAll('.color-row a')];
    expect(swatches.map((a) => a.textContent.trim())).toEqual(['Red', 'Blue']);
    expect(swatches[1].getAttribute('aria-current')).toBe('true');
    // The chosen one is pressed again to leave it.
    expect(link('Blue').getAttribute('href')).not.toContain('color');
    expect(link('Red').getAttribute('href')).toContain('color=red');
    expect(link('Poetry').getAttribute('href')).not.toContain('kind');
  });

  it('searches when typing pauses', async () => {
    const { element, answer, settle } = await open('/collections');
    await answer(['1']);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const input = element.querySelector('input')!;
    for (const typed of ['m', 'mo', 'moon ']) {
      input.value = typed;
      input.dispatchEvent(new Event('input'));
      vi.advanceTimersByTime(100);
    }
    vi.advanceTimersByTime(300);
    vi.useRealTimers();
    await settle();
    expect(await answer([])).toEqual({ q: 'moon' });
    expect(TestBed.inject(Router).url).toBe('/collections?q=moon');
    expect(input.value).toBe('moon ');
    expect(element.textContent).toContain('No collections found');
  });

  it('deals another order with each shuffle', async () => {
    const { element, answer, settle } = await open('/collections');
    await answer(['1', '2']);
    const press = async () => {
      [...element.querySelectorAll('button')]
        .find((b) => b.textContent.trim() === 'Shuffle')!
        .click();
      await settle();
    };
    await press();
    expect(await answer(['2', '1'])).toEqual({ sort: 'shuffle' });
    const [first] = element.querySelectorAll('app-collection-card');
    await press();
    expect(await answer(['2', '1'])).toEqual({ sort: 'shuffle' });
    // Dealt anew, also where a card comes back to its place.
    expect(element.contains(first)).toBe(false);
  });

  it('never shows what somebody else was shown, also when the next list can’t be read', async () => {
    const auth = new StubAuthProvider().signIn();
    const { element, http, settle, answer } = await open('/collections?mine=true', auth);
    http.expectOne('/api/bookmarks/collections').flush([]);
    await answer([], { items: [testCard('1', { mine: true })] });
    expect(names(element)).toEqual(['Collection 1']);
    expect(element.querySelectorAll('.color-row a')).toHaveLength(2);
    await auth.logout();
    await settle();
    expect(names(element)).toEqual([]);
    http
      .expectOne((r) => r.url === '/api/collections')
      .flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(names(element)).toEqual([]);
    expect(element.querySelectorAll('.color-row a')).toHaveLength(0);
    expect(element.textContent).not.toContain('1 collection');
  });

  it('leads to the person’s own collections with a title to add', async () => {
    const { element, http, settle, answer, link } = await open(
      '/collections?mine=true&add=w-1',
      new StubAuthProvider().signIn()
    );
    http.expectOne('/api/bookmarks/collections').flush([]);
    http.expectOne('/api/works/resolve').flush([testWork('w-1', { title: 'Tide' })]);
    const items = [testCard('1', { mine: true }), testCard('2')];
    expect(await answer([], { items })).toEqual({ mine: 'true' });
    await settle();
    expect(element.textContent).toContain('Choose a collection for Tide');
    expect(link('Collection 1').getAttribute('href')).toBe('/collections/1/edit?add=w-1');
    expect(link('Collection 2').getAttribute('href')).toBe('/collections/2');
    expect(link('New collection').getAttribute('href')).toBe('/collections/new?add=w-1');
    expect(link('Yours').getAttribute('aria-current')).toBe('true');
  });
});
