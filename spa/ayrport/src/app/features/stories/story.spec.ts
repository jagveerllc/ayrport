import { HttpClient, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { of } from 'rxjs';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { AUTOSAVE, AutosaveStore } from '@/core/autosave-store';
import type { PublicationKind } from '@/api/types';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { PlayerBridge, type GameLifecycle } from '@/core/player-bridge';
import { testImage } from '../games/media.testing';
import { PlayerDataApi } from '../saves/player-data-api';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { testWorkspace } from '@/core/workspaces/workspace.testing';
import { DiscoveryPage, storyFilters, storyRequest } from './discovery.page';
import { StoryDetailPage } from './story-detail.page';
import { launchParams } from './story-reader.page';
import { Labels } from '@/core/labels';
import { bookmarkLabel, type StoryCard, studioLink } from './story';

const sample: StoryCard = {
  id: 's',
  slug: 'star',
  kind: 'story',
  title: 'A Star',
  description: 'Follows a comet.',
  work: {
    license: '',
    process: '',
    language: 'en',
    minutes: 4,
    author: 'J. Star',
    credits: '',
    narrated: false,
    accessibility: [],
  },
};

describe('story search and reading links', () => {
  it('separates the shareable filters from the choice to see mature themes', () => {
    const raw = convertToParamMap({
      q: '  Sky ',
      label: ['style:motion-comic', 'participation:true', 'style:unknown'],
      narrated: 'false',
      language: 'en',
      length: 'medium',
      includeMature: 'true',
      preview: 'true',
    });
    const known = new Labels(testLabels.story);
    const filtered = storyFilters(raw, known);
    expect(storyRequest(filtered, false)).toEqual({
      sort: 'new',
      q: 'Sky',
      label: ['style:motion-comic', 'participation:true'],
      narrated: 'false',
      language: 'en',
      minMinutes: '6',
      maxMinutes: '15',
    });
    expect(storyRequest(filtered, true)).toHaveProperty('includeMature', 'true');
    expect(storyFilters(raw, null)).toEqual({ q: 'Sky' });
    expect(
      storyFilters(
        convertToParamMap({
          label: '__proto__',
          language: 'any?preview=true',
          length: 'malformed',
        }),
        known
      )
    ).toEqual({});
  });
  it('rechecks the excerpt and revision together without accepting an arbitrary route', () => {
    const query = (raw: string) => launchParams(new URLSearchParams(raw)).toString();
    expect(query('route=https://example.org&choice=1')).toBe('');
    expect(query('excerpt=1&revision=2&route=other')).toBe('excerpt=1&revision=2');
    expect(() => query('excerpt=1')).toThrow();
    expect(() => query('excerpt=1&revision=2&revision=3')).toThrow();
    expect(() => query('preview=true&excerpt=1&revision=2')).toThrow();
    expect(query('preview=true&excerpt=1&revision=2&release=edition')).toBe(
      'excerpt=1&revision=2&preview=true&release=edition'
    );
    expect(studioLink('studio-one', 's')).toEqual(['/w', 'studio-one', 'games', 's']);
    expect(studioLink('https://other', 's')).toEqual(['/studio']);
  });
  it('does not expose choices or arbitrary large values in a chapter label', () => {
    expect(
      bookmarkLabel({
        revision: 'r',
        updatedAt: '',
        data: { sceneTitle: 'S'.repeat(120), completed: false, choices: ['private'] },
      })
    ).toEqual({ chapter: 'S'.repeat(80), completed: false });
  });
});

describe('discovery and maturity', () => {
  afterEach(() => vi.unstubAllGlobals());
  function setup(
    signedIn = true,
    kinds: PublicationKind[] = ['game', 'story'],
    storyExcerpts = false
  ) {
    const stub = new StubAuthProvider();
    if (signedIn) stub.signIn();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideStubAuth(stub),
        provideTestInstance({ kinds, labels: testLabels, storyExcerpts }),
      ],
    });
    return TestBed.inject(HttpTestingController);
  }
  /** Answers one of the first page's lists: the newest titles, or the ones operators chose. */
  function answer(
    http: HttpTestingController,
    url: string,
    page: { items: unknown[]; nextCursor?: string },
    featured = false
  ) {
    http.expectOne((r) => r.url === url && r.params.has('featured') === featured).flush(page);
  }
  function answerChosen(
    http: HttpTestingController,
    games: unknown[] = [],
    stories: unknown[] = []
  ) {
    answer(http, '/api/games', { items: games }, true);
    answer(http, '/api/stories', { items: stories }, true);
  }
  /** Once Home's lists are there, it asks for the day's challenge and the game jams. */
  async function answerRest(http: HttpTestingController, fixture: { detectChanges(): void }) {
    const daily = await vi.waitFor(() => {
      fixture.detectChanges();
      return http.expectOne('/api/explore/daily');
    });
    daily.flush({ day: '2026-12-22', challenge: null });
    http.expectOne('/api/jams').flush({ items: [], canManage: false });
  }
  const mature = {
    ...sample,
    id: 'm',
    title: 'Last Winter',
    suitability: 'mature',
    contentNotes: 'Bereavement',
    requiresAcknowledgement: true,
  };
  it('requests both kinds, excludes sensitive titles and shows only confirmed progress', async () => {
    const http = setup();
    const fixture = TestBed.createComponent(DiscoveryPage);
    fixture.detectChanges();
    answer(http, '/api/stories', { items: [sample, mature] });
    answer(http, '/api/games', { items: [{ id: 'g', title: 'Space Race', kind: 'game' }] });
    answerChosen(http);
    (await vi.waitFor(() => http.expectOne('/api/continue'))).flush([mature, sample]);
    await answerRest(http, fixture);
    await fixture.whenStable();
    fixture.detectChanges();
    const page: HTMLElement = fixture.nativeElement;
    expect(page.textContent).toContain('Space Race');
    expect(page.textContent).toContain('A Star');
    expect(page.textContent).not.toContain('Last Winter');
    expect(page.querySelector('[href="/stories/s/read"]')).toBeTruthy();
    http.verify();
  });
  it('shows poems on a shelf of their own where the instance lists them, also in a search', async () => {
    const http = setup(false, ['game', 'story', 'poem', 'image']);
    const fixture = TestBed.createComponent(DiscoveryPage);
    fixture.detectChanges();
    answer(http, '/api/stories', { items: [] });
    answer(http, '/api/games', { items: [] });
    answerChosen(http);
    const page: HTMLElement = fixture.nativeElement;
    const works = (kind: string) =>
      vi.waitFor(() => {
        fixture.detectChanges();
        return http.expectOne((r) => r.url === '/api/works' && r.params.get('kind') === kind);
      });
    const poem = (id: string) => ({
      id,
      kind: 'poem',
      title: `Poem ${id}`,
      author: 'Jo',
      excerpt: 'The waves',
    });
    (await works('image')).flush({ items: [] });
    (await works('poem')).flush({ items: ['1', '2', '3', '4', '5', '6', '7', '8'].map(poem) });
    await answerRest(http, fixture);
    const shelf = () => page.querySelector('[aria-label="Poetry"]');
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(shelf()?.querySelectorAll('[href^="/poetry/"]')).toHaveLength(6);
    });
    expect(page.querySelector('[aria-label="Graphics"]')).toBeNull();

    await TestBed.inject(Router).navigateByUrl('/?q=sea');
    (await works('image')).flush({ items: [] });
    answer(http, '/api/stories', { items: [] });
    answer(http, '/api/games', { items: [] });
    const search = await works('poem');
    expect(search.request.params.get('q')).toBe('sea');
    search.flush({ items: ['1', '2', '3', '4', '5', '6', '7', '8'].map(poem) });
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(shelf()?.querySelectorAll('[href^="/poetry/"]')).toHaveLength(8);
    });
    expect(shelf()!.querySelector('[href="/poetry?q=sea"]')).not.toBeNull();
    http.verify();
  });
  it('puts a chosen title first, and the newest where none is chosen', async () => {
    const http = setup(false);
    const fixture = TestBed.createComponent(DiscoveryPage);
    fixture.detectChanges();
    const media = { logo: null, gallery: [testImage('p')] };
    const chosen = { id: 'c', title: 'Lighthouse', kind: 'game', media };
    answer(http, '/api/stories', { items: [{ ...sample, title: 'Newest story', media }] });
    answer(http, '/api/games', {
      items: [{ id: 'g', title: 'Newest game', kind: 'game', media }, chosen],
    });
    const page: HTMLElement = fixture.nativeElement;
    const spotlight = () =>
      [...page.querySelectorAll('.feature h2')].map((h) => h.textContent?.trim());
    fixture.detectChanges();
    expect(spotlight()).toEqual([]);
    answerChosen(http, [chosen]);
    await answerRest(http, fixture);
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(spotlight()).toEqual(['Lighthouse', 'Newest story']);
    });
    expect(page.querySelectorAll('[href="/games/c"]')).toHaveLength(1);
    http.verify();
  });
  it('shows the newest titles of every kind that the person’s teams share with them', async () => {
    const http = setup();
    TestBed.inject(WorkspaceService).setWorkspaces([
      testWorkspace({ id: 'me', slug: 'me', kind: 'Personal' }),
      testWorkspace({ id: 'art', slug: 'art' }),
      testWorkspace({ id: 'lab', slug: 'lab' }),
    ]);
    const fixture = TestBed.createComponent(DiscoveryPage);
    fixture.detectChanges();
    const title = (id: string, kind: string, name: string, publishedAt: string) => ({
      id,
      title: `Title ${id}`,
      kind,
      maker: { id: 'ws_' + id, kind: 'team', handle: id, name, picture: null },
      publishedAt,
    });
    http
      .expectOne('/api/workspaces/art/team-works')
      .flush({ items: [title('a', 'poem', 'Art club', '2026-12-01T00:00:00Z')] });
    http
      .expectOne('/api/workspaces/lab/team-works')
      .flush({ items: [title('b', 'game', 'Lab', '2026-12-02T00:00:00Z')] });
    answer(http, '/api/stories', { items: [] });
    answer(http, '/api/games', { items: [] });
    answerChosen(http);
    (await vi.waitFor(() => http.expectOne('/api/continue'))).flush([]);
    await answerRest(http, fixture);
    await fixture.whenStable();
    fixture.detectChanges();
    const shelf = (fixture.nativeElement as HTMLElement).querySelector(
      '[aria-label="From your teams"]'
    );
    expect([...shelf!.querySelectorAll('a')].map((a) => a.getAttribute('href'))).toEqual([
      '/games/b',
      '/poetry/a',
    ]);
    expect(shelf!.textContent).toContain('Art club');
    http.verify();
  });
  it('loads neither media nor discussion nor bookmarks before the content notice is confirmed', async () => {
    const http = setup();
    const route = TestBed.inject(ActivatedRoute);
    Object.defineProperty(route, 'paramMap', { value: of(convertToParamMap({ storyId: 'm' })) });
    const fixture = TestBed.createComponent(StoryDetailPage);
    fixture.detectChanges();
    http.expectOne('/api/stories/m').flush(mature);
    await fixture.whenStable();
    fixture.detectChanges();
    const page: HTMLElement = fixture.nativeElement;
    expect(page.textContent).toContain('Bereavement');
    expect(page.textContent).not.toContain('Follows a comet.');
    expect(page.querySelector('img,iframe,app-discussion')).toBeNull();
    page.querySelector<HTMLButtonElement>('.btn-primary')!.click();
    const ack = http.expectOne('/api/games/m/acknowledge');
    expect(ack.request.body).toEqual({ contentNotes: 'Bereavement' });
    ack.flush(null, { status: 204, statusText: 'No Content' });
    await fixture.whenStable();
    fixture.detectChanges();
    http.expectOne('/api/stories/m').flush(null, { status: 404, statusText: 'Unavailable' });
    http.verify();
  });
  it('offers a paid story’s free scene without reading saved progress or launching the full story', async () => {
    const http = setup(true, ['story'], true);
    const route = TestBed.inject(ActivatedRoute);
    Object.defineProperty(route, 'paramMap', { value: of(convertToParamMap({ storyId: 's' })) });
    const read = vi.spyOn(TestBed.inject(PlayerDataApi), 'autosave');
    const fixture = TestBed.createComponent(StoryDetailPage);
    fixture.detectChanges();
    http.expectOne('/api/stories/s').flush({
      ...sample,
      purchase: {
        url: 'https://accounts.example/marketplace?offer=listing-a',
        offers: [{ kind: 'sale', amount: 100, currency: 'usd' }],
      },
    });
    await fixture.whenStable();
    http
      .expectOne('/api/stories/s/excerpts')
      .flush([{ gameletId: 'free', title: 'First chapter', durationSeconds: 20 }]);
    fixture.detectChanges();
    const page: HTMLElement = fixture.nativeElement;
    expect(page.querySelector('[data-testid=read], app-discussion')).toBeNull();
    expect(page.querySelector('a[href*="excerpt=free"]')).not.toBeNull();
    expect(page.textContent).toContain('personal, nontransferable license');
    expect(read).not.toHaveBeenCalled();
    http.expectOne('/api/bookmarks').flush([]);
    http.verify();
  });

  it('resumes the last scene and asks before replaying from the beginning', async () => {
    const http = setup();
    const route = TestBed.inject(ActivatedRoute);
    Object.defineProperty(route, 'paramMap', { value: of(convertToParamMap({ storyId: 's' })) });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    vi.spyOn(TestBed.inject(PlayerDataApi), 'autosave').mockResolvedValue({
      revision: 'last',
      updatedAt: '2026-01-01T12:00:00Z',
      data: { sceneTitle: 'Doorstep', completed: true, offsetSeconds: 4 },
    });
    const fixture = TestBed.createComponent(StoryDetailPage);
    fixture.detectChanges();
    http.expectOne('/api/stories/s').flush(sample);
    await fixture.whenStable();
    fixture.detectChanges();
    http.expectOne((r) => r.url === '/api/games/s/comments').flush({ items: [], enabled: false });
    http.expectOne('/api/bookmarks').flush([]);
    const page: HTMLElement = fixture.nativeElement;
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(page.querySelector('.title-words')!.textContent).toMatch(/Doorstep\s*Resume/);
    });
    const button = (text: string) =>
      [...page.querySelectorAll('button')].find((b) => b.textContent.includes(text))!;
    button('Resume').click();
    expect(navigate).toHaveBeenCalledWith(['/stories', 's', 'read'], {
      queryParams: {},
      state: { storyIntent: 'resume' },
    });
    navigate.mockClear();
    button('Read again').click();
    fixture.detectChanges();
    expect(navigate).not.toHaveBeenCalled();
    page.querySelector<HTMLButtonElement>('[data-testid=confirm]')!.click();
    expect(navigate).toHaveBeenCalledWith(['/stories', 's', 'read'], {
      queryParams: {},
      state: { storyIntent: 'restart' },
    });
    http.verify();
  });
  it('limits guest history to current titles and stores only timestamps for display', async () => {
    vi.stubGlobal('IDBKeyRange', IDBKeyRange);
    const factory = new IDBFactory();
    for (const id of ['a', 'hidden']) {
      const store = new AutosaveStore(factory, id, null, false);
      await store.guestRequest('save', {
        slot: AUTOSAVE,
        data: { choices: ['private'] },
        expectedRevision: null,
      });
    }
    const results = await AutosaveStore.deviceHistory(factory, ['a', 'b']);
    expect(results).toEqual([{ id: 'a', updatedAt: expect.any(String) }]);
  });
  it('finds a guest bookmark on a later public page without transmitting saved IDs', async () => {
    const factory = new IDBFactory();
    vi.stubGlobal('IDBKeyRange', IDBKeyRange);
    vi.stubGlobal('indexedDB', factory);
    const store = new AutosaveStore(factory, 'older-story', null, false);
    await store.guestRequest('save', {
      slot: AUTOSAVE,
      data: { choices: ['private'] },
      expectedRevision: null,
    });
    const pending = new AutosaveStore(factory, 'pending-game', 'member', false);
    await pending.stage({ data: {}, expectedRevision: 'r1', requestKey: 'key' });
    expect(await AutosaveStore.deviceCount(factory)).toBe(1);
    const http = setup(false);
    const fixture = TestBed.createComponent(DiscoveryPage);
    fixture.detectChanges();
    const page = Array.from({ length: 24 }, (_, i) => ({ ...sample, id: 's' + i }));
    answer(http, '/api/stories', { items: page, nextCursor: 'p2' });
    answer(http, '/api/games', { items: [] });
    answerChosen(http);
    await vi.waitFor(() => {
      const next = http.expectOne('/api/stories?sort=new&cursor=p2');
      next.flush({
        items: [{ ...sample, id: 'older-story', title: 'Previous edition' }, ...page.slice(1)],
      });
    });
    await answerRest(http, fixture);
    await vi.waitFor(() => {
      fixture.detectChanges();
      const links = (fixture.nativeElement as HTMLElement).querySelector('[aria-label="Continue"]');
      expect(links?.textContent).toContain('Previous edition');
      expect(links?.textContent).not.toContain('private');
    });
    http.verify();
  });
});

describe('story host isolation', () => {
  function host(preview: boolean, lifecycle: GameLifecycle = {}) {
    const child = { postMessage: vi.fn() };
    const view = new EventTarget() as Window;
    const http = { post: vi.fn(), get: vi.fn(), put: vi.fn() };
    const origin = 'https://launch.test';
    const nonce = '1234567890abcdef1234567890abcdef';
    const bridge = new PlayerBridge(
      { contentWindow: child } as unknown as HTMLIFrameElement,
      view,
      http as unknown as HttpClient,
      's',
      {
        embedUrl: origin + '/#ticket=x',
        contentOrigin: origin,
        bridgeNonce: nonce,
        expiresAt: '',
        canSave: true,
      },
      () => true,
      preview,
      lifecycle,
      undefined,
      true
    );
    const request = async (method: string, payload: Record<string, unknown>) => {
      const data = {
        protocol: 'ayrport.bridge',
        version: 2,
        type: 'request',
        method,
        payload,
        nonce,
        id: 'r1',
      };
      child.postMessage.mockClear();
      view.dispatchEvent(
        new MessageEvent('message', { origin, source: child as unknown as Window, data })
      );
      await vi.waitFor(() => expect(child.postMessage).toHaveBeenCalled());
      return child.postMessage.mock.calls.at(-1)?.[0];
    };
    return { bridge, child, request, http };
  }
  it('checks the trusted reader before a sample trial can replace or remove a saved chapter', async () => {
    const approve = vi.fn(async () => false);
    const { bridge, http, request } = host(false, { allowStoryWrite: approve });
    const slot = 'autosave';
    const write = { slot, data: { sceneId: 'another' }, requestKey: 'k', expectedRevision: 'r1' };
    expect(await request('save', write)).toMatchObject({ error: { code: 'forbidden' } });
    expect(await request('deleteSave', { slot, expectedRevision: 'r1' })).toMatchObject({
      error: { code: 'forbidden' },
    });
    expect(approve).toHaveBeenCalledWith(slot, 'deleteSave', 'r1');
    expect(http.put).not.toHaveBeenCalled();
    approve.mockResolvedValue(true);
    http.put.mockReturnValue(of({ revision: 'r2', updatedAt: '2026-01-01' }));
    expect(await request('save', write)).toMatchObject({ ok: true });
    expect(http.put).toHaveBeenCalledTimes(1);
    bridge.dispose();
  });
  it('isolates temporary preview state even when the launch advertises account saves', async () => {
    const { bridge, http, request } = host(true);
    const slot = 'autosave';
    expect(await request('capabilities', {})).toMatchObject({
      result: { preview: true, canSave: false, canAutosaveLocally: true },
    });
    expect(await request('loadSave', { slot })).toMatchObject({ result: null });
    const write = { slot, data: { sceneId: 'blue' }, requestKey: 'k', expectedRevision: null };
    const initial = await request('save', write);
    expect(initial.ok).toBe(true);
    expect(await request('save', write)).toEqual(initial);
    expect(await request('save', { ...write, requestKey: 'x' })).toMatchObject({
      error: { code: 'conflict' },
    });
    expect(await request('loadSave', { slot })).toMatchObject({ result: { data: write.data } });
    expect(await request('loadSave', { slot: 'another' })).toMatchObject({
      error: { code: 'forbidden' },
    });
    expect(http.get).not.toHaveBeenCalled();
    expect(http.put).not.toHaveBeenCalled();
    bridge.dispose();
    const next = host(true);
    expect(await next.request('loadSave', { slot })).toMatchObject({ result: null });
    next.bridge.dispose();
  });
  it('disables game services in the reader and scopes commands to the isolated launch', async () => {
    const { bridge, request, http, child } = host(false);
    expect(await request('capabilities', {})).toMatchObject({
      result: {
        canSave: true,
        canAchievements: false,
        canMultiplayer: false,
        canSubmitScores: false,
      },
    });
    expect(await request('submitScore', { board: 'main', score: 2 })).toMatchObject({
      error: { code: 'forbidden' },
    });
    expect(http.post).not.toHaveBeenCalled();
    bridge.storyControl('pause');
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ event: 'story.control', data: { type: 'pause' } }),
      'https://launch.test'
    );
    bridge.dispose();
  });
});
