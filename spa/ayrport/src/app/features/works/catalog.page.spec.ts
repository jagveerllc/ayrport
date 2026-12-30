import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { CatalogPage } from './catalog.page';
import { Library } from './works';

describe('Catalog discovery', () => {
  const card = { id: 'a', title: 'Tide', kind: 'poem', description: 'At sea' };
  let http: HttpTestingController;
  const user = signal<string | null>(null);

  beforeEach(() => {
    user.set(null);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'works', component: CatalogPage },
          { path: 'poetry', component: CatalogPage, data: { kind: 'poem' } },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTestInstance({ kinds: ['poem'], labels: testLabels }),
        {
          provide: Library,
          useValue: {
            auth: { userId: user },
            error: signal(''),
            has: () => false,
            busy: signal(false),
          },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());
  const request = () => http.expectOne((r) => r.url === '/api/works');

  it('keeps the original creator beside a poem excerpt when bylines are shown or hidden', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/poetry', CatalogPage);
    request().flush({
      items: [
        { ...card, excerpt: 'A quiet sea', author: 'New poet', remixCredit: 'Harbor Press' },
        { ...card, id: 'b' },
      ],
      nextCursor: null,
    });
    await Promise.resolve();
    await harness.fixture.whenStable();
    harness.detectChanges();
    const element = harness.routeNativeElement!;
    const [remix, original] = element.querySelectorAll('app-work-card');
    expect(remix.textContent).toContain('A quiet sea');
    expect(remix.textContent).toContain('Original creator · Harbor Press');
    expect(remix.textContent).not.toContain('New poet');
    expect(original.textContent).not.toContain('Original creator');
    const toggle = element.querySelector<HTMLButtonElement>('#filters button[aria-pressed]')!;
    toggle.click();
    harness.detectChanges();
    expect(remix.textContent).toContain('New poet');
    expect(remix.textContent).toContain('Original creator · Harbor Press');
    toggle.click();
    harness.detectChanges();
    expect(remix.textContent).not.toContain('New poet');
    expect(remix.textContent).toContain('Original creator · Harbor Press');
  });

  it('selects the requested order, carries search filters into pagination and resets the cursor on sort', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl(
      '/poetry?q=sea&language=en&sort=undiscovered',
      CatalogPage
    );
    const first = request();
    expect(first.request.params.get('kind')).toBe('poem');
    expect(first.request.params.get('sort')).toBe('undiscovered');
    first.flush({ items: [card], nextCursor: 'p2' });
    await harness.fixture.whenStable();
    const more = page.works.more();
    const next = request();
    expect(next.request.params.get('cursor')).toBe('p2');
    expect(next.request.params.get('q')).toBe('sea');
    expect(next.request.params.get('language')).toBe('en');
    next.flush({ items: [card], nextCursor: null });
    await more;
    expect(page.works.items()).toHaveLength(1);
    await harness.navigateByUrl('/poetry?q=sea&sort=popular', CatalogPage);
    const sorted = request();
    expect(sorted.request.params.get('sort')).toBe('popular');
    expect(sorted.request.params.has('cursor')).toBe(false);
    sorted.flush({ items: [], nextCursor: null });
  });

  it('shows what the people someone follows made, and keeps to them while they search', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/works', CatalogPage);
    request().flush({ items: [card], nextCursor: null });
    await harness.fixture.whenStable();
    const element = harness.routeNativeElement!;
    const pill = () => [...element.querySelectorAll('a')].find((a) => /Following/.test(a.text));
    expect(pill()).toBeUndefined();
    user.set('ada');
    harness.detectChanges();
    request().flush({ items: [card], nextCursor: null });
    await harness.fixture.whenStable();
    expect(pill()!.getAttribute('href')).toBe('/works?following=true');
    await harness.navigateByUrl('/works?following=true', CatalogPage);
    const followed = request();
    expect(followed.request.params.get('following')).toBe('true');
    followed.flush({ items: [], nextCursor: null });
    await harness.fixture.whenStable();
    harness.detectChanges();
    expect(pill()!.getAttribute('aria-current')).toBe('true');
    expect(element.textContent).toContain('Nothing here from anyone you follow.');
    page.search('sea', '');
    await harness.fixture.whenStable();
    const found = request();
    expect(found.request.params.get('q')).toBe('sea');
    expect(found.request.params.get('following')).toBe('true');
    found.flush({ items: [], nextCursor: null });
  });

  it('searches once typing pauses, and not after the person has gone on', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/poetry?q=tide&sort=popular', CatalogPage);
    request().flush({ items: [card], nextCursor: null });
    await harness.fixture.whenStable();
    const box = harness.routeNativeElement!.querySelector<HTMLInputElement>('[type="search"]')!;
    const type = (text: string) => {
      box.value = text;
      box.dispatchEvent(new Event('input'));
    };
    vi.useFakeTimers();
    try {
      type('');
      type('sea ');
      await vi.advanceTimersByTimeAsync(299);
      http.expectNone((r) => r.url === '/api/works');
      await vi.advanceTimersByTimeAsync(1);
      harness.detectChanges();
      const found = request();
      expect(found.request.params.get('q')).toBe('sea');
      expect(found.request.params.get('sort')).toBe('popular');
      found.flush({ items: [], nextCursor: null });
      expect(box.value).toBe('sea ');
      type('sea urchin');
      await harness.navigateByUrl('/works', CatalogPage);
      request().flush({ items: [], nextCursor: null });
      await vi.advanceTimersByTimeAsync(1000);
      expect(TestBed.inject(Router).url).toBe('/works');
    } finally {
      vi.useRealTimers();
    }
  });

  it('picks enabled works without repeating and never replaces the current selection', async () => {
    const harness = await RouterTestingHarness.create();
    const page = await harness.navigateByUrl('/works?q=sea&language=en', CatalogPage);
    const first = request();
    expect(first.request.params.get('sort')).toBe('new');
    first.flush({ items: [card], nextCursor: null });
    await harness.fixture.whenStable();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    for (let i = 0; i < 2; i++) {
      const pick = page.surprise();
      const random = request();
      expect(random.request.params.get('sort')).toBe('surprise');
      expect(random.request.params.get('q')).toBe('sea');
      expect(random.request.params.get('language')).toBe('en');
      random.flush({ items: [card, { ...card, id: 'b' }] });
      await pick;
    }
    expect(navigate.mock.calls.map(([url]) => url).sort()).toEqual(['/poetry/a', '/poetry/b']);
    const empty = page.surprise();
    request().flush({ items: [] });
    await empty;
    expect(page.pickNotice()).toContain('No matching works');
    expect(page.works.items()).toEqual([card]);
    expect(navigate).toHaveBeenCalledTimes(2);
  });
});
