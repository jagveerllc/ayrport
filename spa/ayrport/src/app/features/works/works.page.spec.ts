import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import {
  ActivatedRoute,
  convertToParamMap,
  type Params,
  provideRouter,
  Router,
} from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { WorksPage } from './works.page';
import { stubObjectUrls, testImage } from './media.testing';

const NONE = { items: [], nextCursor: null };

/** The page's address, which another link to the page changes. */
function route(params: Params) {
  const queryParamMap = new BehaviorSubject(convertToParamMap(params));
  return { snapshot: { queryParamMap: queryParamMap.value }, queryParamMap };
}

const FEATURED = '/api/works?featured=true&sort=new';

/** What stands above the list has tests of its own. The list waits for it. */
function answerAbove(featured: unknown[] = []) {
  const http = TestBed.inject(HttpTestingController);
  const answers = {
    [FEATURED]: { items: featured },
    '/api/explore/daily': { challenge: null },
    '/api/jams': { items: [], canManage: false },
  };
  for (const [url, answer] of Object.entries(answers))
    for (const request of http.match(url)) if (!request.cancelled) request.flush(answer);
}

/** Every other request was expected. */
function verify() {
  const http = TestBed.inject(HttpTestingController);
  answerAbove();
  http.match('/api/bookmarks');
  http.verify();
}

describe('WorksPage', () => {
  beforeEach(() => stubObjectUrls());

  afterEach(verify);

  async function render(
    cards: unknown[],
    recent?: unknown[],
    featured?: unknown[],
    answered = true
  ) {
    TestBed.configureTestingModule({
      imports: [WorksPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideTestInstance(),
        provideStubAuth(recent ? new StubAuthProvider().signIn() : new StubAuthProvider()),
      ],
    });
    const fixture = TestBed.createComponent(WorksPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    // Only the catalog (and a signed-in player's recent works): no bundled artwork file is read any more.
    http.expectOne('/api/works').flush({ items: cards });
    if (answered) answerAbove(featured);
    if (recent) http.expectOne('/api/me/recent-works').flush(recent);
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  it('shows a hybrid once and filters public results by a category', async () => {
    const card = {
      id: 'g-1',
      title: 'Foam',
      action: 'listen',
      categories: ['music', 'story'],
    };
    const element = await render([card]);
    const http = TestBed.inject(HttpTestingController);
    const tile = element.querySelector('app-catalog-tile')!;
    expect(tile.textContent).toContain('Listen · Music · Story');
    expect(tile.querySelector('a')!.getAttribute('href')).toBe('/artifacts/g-1');
    const music = Array.from(element.querySelectorAll('button')).find(
      (b) => b.textContent.trim() === 'Music'
    )!;
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    music.click();
    TestBed.tick();
    http.expectOne('/api/works?category=music').flush({ items: [card] });
    await vi.waitFor(() => {
      TestBed.tick();
      expect(music.getAttribute('aria-pressed')).toBe('true');
      expect(element.querySelectorAll('app-catalog-tile')).toHaveLength(1);
    });
  });

  it('shows the list together with what stands above it, or without it when that takes long', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const element = await render([{ id: 'g-1', title: 'Foam' }], [], undefined, false);
    const tiles = () => element.querySelectorAll('.tiles app-catalog-tile').length;
    expect(tiles()).toBe(0);
    vi.advanceTimersByTime(1000);
    TestBed.tick();
    expect(tiles()).toBe(1);
    vi.useRealTimers();
  });

  it('starts with what the operators chose, until something is looked for', async () => {
    const items = Array.from({ length: 9 }, (_, i) => ({ id: `f-${i}`, title: `Chosen ${i}` }));
    const element = await render([{ id: 'g-1', title: 'Foam' }], undefined, items);
    const http = TestBed.inject(HttpTestingController);
    const featured = element.querySelector('[data-testid="featured"]')!;
    expect(featured.querySelectorAll('app-catalog-tile')).toHaveLength(8);
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    [...element.querySelectorAll('button')].find((b) => b.textContent.trim() === 'Music')!.click();
    TestBed.tick();
    http.expectOne('/api/works?category=music').flush(NONE);
    await vi.waitFor(() => {
      TestBed.tick();
      expect(element.querySelector('[data-testid="featured"]')).toBeNull();
    });
  });

  it('shows the titles of whom a person follows, and offers it to nobody else', async () => {
    const element = await render([], []);
    const http = TestBed.inject(HttpTestingController);
    const chip = [...element.querySelectorAll('button')].find(
      (b) => b.textContent.trim() === 'Following'
    )!;
    expect(chip.getAttribute('aria-pressed')).toBe('false');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    chip.click();
    TestBed.tick();
    http.expectOne('/api/works?following=true').flush(NONE);
    await vi.waitFor(() => {
      TestBed.tick();
      expect(element.textContent).toContain('Nothing here from anyone you follow.');
    });
    expect(chip.getAttribute('aria-pressed')).toBe('true');
    expect(navigate.mock.lastCall![1]!.queryParams).toMatchObject({ following: 'true' });

    TestBed.resetTestingModule();
    expect((await render([])).textContent).not.toContain('Following');
  });

  it('lists games with mature themes, with their notes, only for someone who asks', async () => {
    const element = await render([]);
    const http = TestBed.inject(HttpTestingController);
    element.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click();
    TestBed.tick();
    http.expectOne('/api/works?includeMature=true').flush({
      items: [
        {
          id: 'g-2',
          slug: 'b',
          title: 'Last Winter',
          description: '',
          content: { audience: 'mature', notes: ['Bereavement'] },
          requiresAcknowledgement: true,
        },
      ],
    });
    await vi.waitFor(() => {
      TestBed.tick();
      const card = element.querySelector('app-catalog-tile')!.textContent;
      expect(card).toContain('Mature themes');
      expect(card).toContain('Bereavement');
    });
  });

  it("shows each game's cover from the API", async () => {
    const element = await render([
      {
        id: 'g-1',
        slug: 'space-rocks',
        title: 'Space Rocks',
        description: 'Mind the rocks.',
        media: {
          logo: testImage('logo-1', { kind: 'logo', altText: 'A rock' }),
          gallery: [testImage('m-1')],
        },
      },
    ]);
    const cover = element.querySelector<HTMLImageElement>('app-catalog-tile img')!;
    expect(cover.getAttribute('src')).toBe('/api/works/g-1/media/m-1/preview');
    expect(cover.getAttribute('alt')).toBe('');
  });

  it('applies the same search to a separate member catalog and drops its answer after leaving the team', async () => {
    TestBed.configureTestingModule({
      imports: [WorksPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([{ path: 'artifacts', component: WorksPage }]),
        provideTestInstance(),
        provideStubAuth(new StubAuthProvider().signIn()),
        provideTestWorkspaces([
          testWorkspace(),
          testWorkspace({ id: 'personal', slug: 'me', kind: 'Personal' }),
        ]),
      ],
    });
    await TestBed.inject(Router).navigateByUrl('/artifacts');
    const fixture = TestBed.createComponent(WorksPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/works').flush(NONE);
    http.expectOne('/api/me/recent-works').flush([]);
    http
      .expectOne('/api/workspaces/ws-1/team-works')
      .flush({ items: [{ id: 't-1', title: 'Emberwick' }] });
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('#search-scope')?.textContent).toContain('Arcade');
    expect(
      element.querySelector('[data-testid="team-works"] a[href="/artifacts/t-1"]')?.textContent
    ).toContain('Emberwick');
    const box = element.querySelector<HTMLInputElement>('#catalog-search')!;
    box.value = 'glow';
    box.dispatchEvent(new Event('input'));
    box.form!.requestSubmit();
    fixture.detectChanges();
    const publicSearch = http.expectOne('/api/works?q=glow');
    const pending = http.expectOne('/api/workspaces/ws-1/team-works?q=glow');
    TestBed.inject(WorkspaceService).select('me');
    fixture.detectChanges();
    pending.flush({ items: [{ id: 't-2', title: 'Glow of the team' }] });
    publicSearch.flush({ items: [{ id: 'g-2', title: 'Glow worm' }] });
    expect(box.value).toBe('');
    http.expectOne('/api/works').flush(NONE);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.textContent).not.toMatch(/Glow/);
    expect(element.querySelector('[data-testid="team-works"]')).toBeNull();
  });

  it('falls back to initials for a game without media', async () => {
    const element = await render([
      {
        id: 'g-2',
        slug: 'quiet',
        title: 'Quiet Game',
        description: '',
        media: { logo: null, gallery: [] },
      },
      { id: 'g-3', slug: 'older', title: 'Older API', description: '' },
    ]);
    expect(
      [...element.querySelectorAll('app-catalog-tile app-cover')].map((e) => e.textContent?.trim())
    ).toEqual(['QG', 'OA']);
    expect(element.querySelector('img')).toBeNull();
  });

  it('shows a signed-in player the games they played recently, to play again', async () => {
    const at = new Date(Date.now() - 3 * 3_600_000).toISOString();
    const element = await render(
      [],
      [
        {
          work: { id: 'g-9', slug: 'tide', title: 'Tide Runner', description: '' },
          lastPlayedAt: at,
        },
      ]
    );
    const row = element.querySelector('[data-testid="recent-works"]')!;
    expect(row.querySelector('h2')?.textContent).toContain('Continue');
    const link = row.querySelector<HTMLAnchorElement>('a')!;
    expect(link.getAttribute('href')).toBe('/artifacts/g-9/open');
    expect(link.textContent).toContain('Tide Runner');
    expect(row.textContent).toContain('Opened 3 hours ago');
  });

  it('shows no recent games to a signed-out visitor, or when there are none', async () => {
    const element = await render([]);
    expect(element.querySelector('[data-testid="recent-works"]')).toBeNull();
  });
});

describe('WorksPage search', () => {
  beforeEach(() => stubObjectUrls());
  afterEach(verify);

  it('searches the catalog for what is typed, and goes back to every game', async () => {
    TestBed.configureTestingModule({
      imports: [WorksPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideTestInstance(),
        provideStubAuth(new StubAuthProvider()),
      ],
    });
    const fixture = TestBed.createComponent(WorksPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const element = fixture.nativeElement as HTMLElement;
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    http
      .expectOne('/api/works')
      .flush({ items: [{ id: 'g-1', slug: 'a', title: 'Moonstack', description: '' }] });
    answerAbove();
    await settle();

    const box = element.querySelector<HTMLInputElement>('input[type="search"]')!;
    box.value = '  moon & stars ';
    box.dispatchEvent(new Event('input'));
    box.form!.requestSubmit();
    fixture.detectChanges();
    http.expectOne('/api/works?q=moon%20%26%20stars').flush(NONE);
    await settle();
    expect(element.querySelector('[data-testid="catalog-title"]')?.textContent).toContain(
      'Artifacts, “moon & stars”'
    );
    expect(element.textContent).toContain('No artifacts match “moon & stars”');

    [...element.querySelectorAll('button')]
      .find((b) => b.textContent?.includes('Show all artifacts'))!
      .click();
    fixture.detectChanges();
    http
      .expectOne('/api/works')
      .flush({ items: [{ id: 'g-1', slug: 'a', title: 'Moonstack', description: '' }] });
    answerAbove();
    await settle();
    expect(element.querySelector('[data-testid="catalog-title"]')?.textContent).toContain(
      'All artifacts'
    );
    expect(box.value).toBe('');
  });

  it('shows one label of a type at a time, with the search, and names each card’s main label', async () => {
    TestBed.configureTestingModule({
      imports: [WorksPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideTestInstance({ labels: testLabels }),
        provideStubAuth(new StubAuthProvider()),
      ],
    });
    const fixture = TestBed.createComponent(WorksPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const element = fixture.nativeElement as HTMLElement;
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    const chip = (label: string) =>
      [...element.querySelectorAll<HTMLButtonElement>('[data-testid="label-buttons"] button')].find(
        (b) => b.textContent?.trim() === label
      )!;
    http.expectOne('/api/works').flush({
      items: [
        {
          id: 'g-1',
          slug: 'a',
          title: 'Moonstack',
          description: '',
          labels: { genre: 'puzzle', multiplayer: true },
        },
        { id: 'g-2', slug: 'b', title: 'Rally Court', description: '', labels: {} },
      ],
    });
    answerAbove();
    await settle();
    expect(chip('All').getAttribute('aria-pressed')).toBe('true');
    expect(
      [...element.querySelectorAll('app-catalog-tile')].map((e) =>
        e.querySelector('.tile-line')?.textContent?.trim()
      )
    ).toEqual(['Puzzle', undefined]);

    const picker = element.querySelector<HTMLSelectElement>('[data-testid="label-genre"]')!;
    picker.value = 'genre:puzzle';
    picker.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    http.expectOne('/api/works?label=genre:puzzle').flush({
      items: [
        { id: 'g-1', slug: 'a', title: 'Moonstack', description: '', labels: { genre: 'puzzle' } },
      ],
    });
    await settle();
    expect(chip('Puzzle').getAttribute('aria-pressed')).toBe('true');
    expect(picker.value).toBe('genre:puzzle');
    expect(chip('All').getAttribute('aria-pressed')).toBe('false');
    expect(element.querySelector('[data-testid="catalog-title"]')?.textContent?.trim()).toBe(
      'Artifacts, Puzzle'
    );

    const box = element.querySelector<HTMLInputElement>('input[type="search"]')!;
    box.value = 'orb';
    box.dispatchEvent(new Event('input'));
    box.form!.requestSubmit();
    fixture.detectChanges();
    http.expectOne('/api/works?q=orb&label=genre:puzzle').flush(NONE);
    await settle();
    expect(element.querySelector('[data-testid="catalog-title"]')?.textContent?.trim()).toBe(
      'Artifacts, Puzzle, “orb”'
    );
    expect(element.textContent).toContain('No artifacts match “orb”');

    chip('All').click();
    fixture.detectChanges();
    http.expectOne('/api/works?q=orb').flush(NONE);
    await settle();
    chip('Racing').click();
    fixture.detectChanges();
    http.expectOne('/api/works?q=orb&label=genre:racing').flush(NONE);
    await settle();
    [...element.querySelectorAll('button')]
      .find((b) => b.textContent?.includes('Show all artifacts'))!
      .click();
    fixture.detectChanges();
    http.expectOne('/api/works').flush(NONE);
    await settle();
    expect(chip('All').getAttribute('aria-pressed')).toBe('true');
    expect(box.value).toBe('');
  });
});

describe('WorksPage label address', () => {
  beforeEach(() => stubObjectUrls());
  afterEach(verify);

  it('starts from the address’s labels, and ignores one it doesn’t know', async () => {
    for (const [label, url] of [
      ['genre:racing', '/api/works?label=genre:racing'],
      ['genre:fps', '/api/works'],
    ]) {
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        imports: [WorksPage],
        providers: [
          provideHttpClient(),
          provideHttpClientTesting(),
          provideRouter([]),
          provideTestInstance({ labels: testLabels }),
          provideStubAuth(new StubAuthProvider()),
          {
            provide: ActivatedRoute,
            useValue: route({ label }),
          },
        ],
      });
      const fixture = TestBed.createComponent(WorksPage);
      fixture.detectChanges();
      TestBed.inject(HttpTestingController).expectOne(url).flush(NONE);
      await fixture.whenStable();
      verify();
    }
  });

  it('shows every game again when the menu leads to the page without a filter', async () => {
    const address = route({ label: 'genre:racing', q: 'moon' });
    TestBed.configureTestingModule({
      imports: [WorksPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideTestInstance({ labels: testLabels }),
        provideStubAuth(new StubAuthProvider()),
        { provide: ActivatedRoute, useValue: address },
      ],
    });
    const fixture = TestBed.createComponent(WorksPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/works?q=moon&label=genre:racing').flush(NONE);
    await fixture.whenStable();

    address.queryParamMap.next(convertToParamMap({}));
    fixture.detectChanges();
    http.expectOne('/api/works').flush(NONE);
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('[data-testid="catalog-title"]')?.textContent).toContain(
      'All artifacts'
    );
    expect(element.querySelector<HTMLInputElement>('input[type="search"]')!.value).toBe('');
  });
});

describe('WorksPage order, labels and devices', () => {
  beforeEach(() => stubObjectUrls());
  afterEach(verify);

  it('sorts and filters from the address, and changes both from the page', async () => {
    TestBed.configureTestingModule({
      imports: [WorksPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideTestInstance({ labels: testLabels }),
        provideStubAuth(new StubAuthProvider()),
        {
          provide: ActivatedRoute,
          useValue: route({ sort: 'top', touch: 'true' }),
        },
      ],
    });
    const fixture = TestBed.createComponent(WorksPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const element = fixture.nativeElement as HTMLElement;
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    http.expectOne('/api/works?sort=top&touch=true').flush({
      items: [
        { id: 'g-1', slug: 'a', title: 'Moonstack', description: '' },
        { id: 'g-2', slug: 'b', title: 'Rally Court', description: '' },
      ],
    });
    await settle();
    const pick = (id: string, value: string) => {
      const select = element.querySelector<HTMLSelectElement>(id)!;
      select.value = value;
      select.dispatchEvent(new Event('change'));
      fixture.detectChanges();
    };
    const sort = element.querySelector<HTMLSelectElement>('[data-testid="catalog-sort"]')!;
    expect(element.querySelector<HTMLSelectElement>('#catalog-device')!.value).toBe('touch');
    expect(sort.value).toBe('top');
    expect(element.querySelector('[data-testid="catalog-title"]')?.textContent?.trim()).toBe(
      'Artifacts'
    );
    expect(
      [...element.querySelectorAll('app-catalog-tile h3')].map((e) => e.textContent?.trim())
    ).toEqual(['Moonstack', 'Rally Court']);

    pick('[data-testid="catalog-sort"]', 'new');
    http.expectOne('/api/works?sort=new&touch=true').flush(NONE);
    await settle();
    expect(element.textContent).toContain('No artifacts match');

    pick('#catalog-device', 'controller');
    http.expectOne('/api/works?sort=new&controller=true').flush(NONE);
    await settle();
    pick('[data-testid="label-multiplayer"]', 'multiplayer:true');
    http.expectOne('/api/works?sort=new&label=multiplayer:true&controller=true').flush(NONE);
    await settle();
    pick('#catalog-device', '');
    http.expectOne('/api/works?sort=new&label=multiplayer:true').flush(NONE);
    await settle();

    pick('[data-testid="label-multiplayer"]', '');
    http.expectOne('/api/works?sort=new').flush(NONE);
    await settle();
    pick('[data-testid="catalog-sort"]', 'popular');
    http.expectOne('/api/works').flush(NONE);
    await settle();
  });
});
