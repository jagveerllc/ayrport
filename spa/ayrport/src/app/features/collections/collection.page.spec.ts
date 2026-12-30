import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { provideTestApp, StubAuthProvider } from '@jagveerllc/platform/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { CollectionPage } from './collection.page';
import type { Collection } from './collections';
import { testCard, testCollection, testItems, testWork } from './collections.testing';

describe('CollectionPage', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  async function open(auth = new StubAuthProvider()) {
    TestBed.configureTestingModule({
      providers: [
        provideTestApp({ auth }),
        provideRouter([
          { path: 'collections/:id', component: CollectionPage },
          { path: '**', children: [] },
        ]),
        provideTestInstance({ kinds: ['game', 'poem'] }),
      ],
    });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/collections/c-1');
    const http = TestBed.inject(HttpTestingController);
    const settle = async () => {
      await new Promise((resolve) => setTimeout(resolve));
      await harness.fixture.whenStable();
      harness.detectChanges();
    };
    const show = async (collection: Collection, others: string[] = []) => {
      http.expectOne('/api/collections/c-1').flush(collection);
      await settle();
      http
        .expectOne('/api/collections?sort=shuffle')
        .flush({ items: others.map((id) => testCard(id)), nextCursor: null });
      await settle();
    };
    const element = harness.routeNativeElement!;
    const button = (name: string) =>
      [...element.querySelectorAll('button')].find((b) => b.textContent.trim() === name);
    return { element, http, settle, show, button };
  }

  const ours = (more: Partial<Collection> = {}) =>
    testCollection({ mine: false, visibility: 'public', ...more });

  it('offers another try when it did not load, and none when it is not there', async () => {
    const { element, http, settle } = await open();
    http.expectOne('/api/collections/c-1').error(new ProgressEvent('error'));
    await settle();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('Could not load');
    expect(element.textContent).not.toContain('withdrawn');
    element.querySelector<HTMLButtonElement>('app-load-error button')!.click();
    http
      .expectOne('/api/collections/c-1')
      .flush({ code: 'not-found' }, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(element.querySelector('app-load-error')).toBeNull();
    expect(element.querySelector('[role="status"]')?.textContent).toContain('withdrawn');
  });

  it('shows what is inside by kind, and up to four others', async () => {
    const { element, settle, show, button } = await open();
    const items = [
      ...testItems(8),
      { work: testWork('g', { kind: 'game' }), note: 'Play it twice' },
    ];
    await show(ours({ items }), ['c-1', '2', '3', '4', '5', '6']);
    expect(element.querySelectorAll('app-work-card')).toHaveLength(9);
    expect(element.textContent).toContain('Play it twice');
    expect([...element.querySelectorAll('.others h3')].map((h) => h.textContent.trim())).toEqual([
      'Collection 2',
      'Collection 3',
      'Collection 4',
      'Collection 5',
    ]);
    button('Artifacts')!.click();
    await settle();
    expect(element.querySelectorAll('app-work-card')).toHaveLength(1);
    expect(element.querySelector('a[href$="/edit"]')).toBeNull();
    expect(button('Report this collection')).toBeDefined();
  });

  it('opens any of its titles', async () => {
    const { settle, show, button } = await open();
    await show(ours({ items: testItems(3) }));
    vi.spyOn(Math, 'random').mockReturnValue(0.5);
    button('Surprise me')!.click();
    await settle();
    vi.restoreAllMocks();
    expect(TestBed.inject(Router).url).toBe('/poetry/1');
  });

  it('shows the required credit with a collected poem excerpt and the curator’s note', async () => {
    const { element, show } = await open();
    const work = testWork('p', { excerpt: 'A quiet sea', remixCredit: 'Harbor Press' });
    await show(ours({ items: [{ work, note: 'Read at dusk' }] }));
    const card = element.querySelector('app-work-card')!;
    expect(card.textContent).toContain('A quiet sea');
    expect(card.textContent).toContain('Original creator · Harbor Press');
    expect(card.textContent).toContain('Read at dusk');
  });

  it('shows its owner a new cover once it has been checked', async () => {
    const { element, http, settle, show, button } = await open(new StubAuthProvider().signIn());
    http.expectOne('/api/bookmarks/collections').flush([]);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    const showing = show(testCollection({ upload: { status: 'Pending' } }));
    await vi.advanceTimersByTimeAsync(10);
    await showing;
    expect(element.querySelector('[role="status"]')!.textContent).toContain('is being checked');
    expect(element.querySelector('a[href="/collections/c-1/edit"]')).not.toBeNull();
    expect(button('Report this collection')).toBeUndefined();
    await vi.advanceTimersByTimeAsync(2000);
    const { cover } = testCard('1');
    http.expectOne('/api/collections/c-1').flush(testCollection({ cover }));
    await vi.advanceTimersByTimeAsync(10);
    vi.useRealTimers();
    await settle();
    expect(element.textContent).not.toContain('is being checked');
    expect(element.querySelector('.title-picture')).not.toBeNull();
    http.match('/covers/1/full');
  });
});
