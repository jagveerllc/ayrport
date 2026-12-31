import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthService } from '@jagveerllc/platform/auth';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { WorkDetailPage } from './work-detail.page';
import { stubObjectUrls, testImage } from './media.testing';
import type { WorkFile } from './work-view';

const work = {
  id: 'test-game',
  slug: 'test-game',
  title: 'Test game',
  description: 'A preview',
  public: true,
};
const file: WorkFile = {
  id: 'org.example.test',
  version: '1.2.0',
  fingerprint: 'f'.repeat(64),
  bytes: 1_500_000,
  source: false,
  language: 'en',
  creators: [{ name: 'Ada Lovelace', role: 'Music' }],
  cover: { alt: 'A ship over a hill' },
  content: { audience: 'everyone', notes: [] },
  accessibility: { features: ['captions'], hazards: ['none'], controls: ['fullKeyboardControl'] },
};

afterEach(() => {
  const http = TestBed.inject(HttpTestingController);
  // The work page's scoreboards and achievements have their own tests (work-boards.spec.ts,
  // work-achievements.spec.ts).
  for (const list of ['/scores', '/similar', '/bookmarks'])
    for (const request of http.match((r) => r.url.endsWith(list))) request.flush([]);
  for (const request of http.match((r) => r.url.endsWith('/achievements')))
    request.flush({
      total: 0,
      unlocked: null,
      players: 0,
      windowDays: 30,
      hiddenLocked: 0,
      achievements: [],
    });
  for (const request of http.match((r) => r.url.endsWith('/previews'))) {
    if (!request.cancelled) request.flush([]);
  }
  for (const request of http.match((r) => r.url.endsWith('/comments')))
    request.flush({ items: [], nextCursor: null, comments: 0, enabled: true, canManage: false });
  http.verify();
});

/** The page for `workId`, with a player signed in or not; `params` moves it to another work. */
function setup(signedIn: boolean, workId = work.id) {
  const query = new BehaviorSubject(convertToParamMap({}));
  const params = new BehaviorSubject(convertToParamMap({ workId }));
  const login = vi.fn();
  const userId = signal<string | null>(signedIn ? 'member' : null);
  TestBed.configureTestingModule({
    imports: [WorkDetailPage],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideTestInstance({ labels: testLabels }),
      {
        provide: ActivatedRoute,
        useValue: {
          paramMap: params,
          queryParamMap: query,
          snapshot: {
            paramMap: convertToParamMap({ workId }),
            queryParamMap: convertToParamMap({}),
          },
        },
      },
      {
        provide: AuthService,
        useValue: {
          loading: signal(false),
          isAuthenticated: signal(signedIn),
          userId,
          login,
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(WorkDetailPage);
  fixture.detectChanges();
  const http = TestBed.inject(HttpTestingController);
  const element = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await fixture.whenStable();
    fixture.detectChanges();
  };
  return { fixture, http, element, params, query, login, userId, settle };
}

describe('WorkDetailPage', () => {
  it('uses the release action and links each category back to discovery', async () => {
    const { http, element, settle } = setup(false);
    http.expectOne('/api/works/test-game').flush({
      ...work,
      action: 'read',
      categories: ['short-story', 'picture'],
    });
    await settle();
    const button = element.querySelector('[data-testid="play"]')!;
    expect(button.textContent).toContain('Read');
    expect(button.getAttribute('href')).toBe('/artifacts/test-game/open');
    const tags = element.querySelectorAll('[data-testid="work-tags"] a');
    expect(Array.from(tags, (a) => a.getAttribute('href'))).toEqual([
      '/artifacts?category=short-story',
      '/artifacts?category=picture',
    ]);
  });

  it("leaves out those of the maker's own words that a label says already", async () => {
    const { http, element, settle } = setup(false);
    http.expectOne('/api/works/test-game').flush({
      ...work,
      labels: { genre: 'puzzle', multiplayer: true },
      tags: ['Puzzle', 'multiplayer', 'tides'],
    });
    await settle();
    const tags = element.querySelectorAll('[data-testid="work-tags"] a');
    expect(Array.from(tags, (a) => a.textContent!.trim())).toEqual(['Multiplayer', 'tides']);
  });

  it('has its maker and its name in its address, and in that of its start', async () => {
    const { http, element, settle } = setup(false);
    const maker = { id: 'ws_1', kind: 'team', handle: 'moonlit', name: 'Moonlit', picture: null };
    http.expectOne('/api/works/test-game').flush({ ...work, maker });
    await settle();
    expect(element.querySelector('[data-testid="play"]')!.getAttribute('href')).toBe(
      '/u/moonlit/test-game/open'
    );
  });

  it('asks a private title for no previews and no comments', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/works/test-game').flush({ ...work, public: false });
    await settle();
    http.expectNone('/api/works/test-game/previews');
    http.expectNone('/api/works/test-game/comments');
    expect(element.querySelector('app-previews, app-discussion')).toBeNull();
    expect(element.querySelector('[data-testid="play"]')).not.toBeNull();
  });

  it('starts at a chapter', async () => {
    const { http, element, settle } = setup(false);
    const chapters = [
      { id: 'one', title: 'The hill' },
      { id: 'two', title: 'The sea' },
    ];
    http.expectOne('/api/works/test-game').flush({ ...work, file: { ...file, chapters } });
    await settle();
    const links = [...element.querySelectorAll('[data-testid="work-chapters"] a')];
    expect(links.map((link) => [link.textContent, link.getAttribute('href')])).toEqual([
      ['The hill', '/artifacts/test-game/open?chapter=one'],
      ['The sea', '/artifacts/test-game/open?chapter=two'],
    ]);
  });

  it('shows a game that has to be bought with its price, and asks for nothing that comes with playing it', async () => {
    const { http, element, settle, login } = setup(false);
    const url = 'https://account.example.com/marketplace?product=ayrport&resource=winter-pass';
    const offer = { label: 'Winter pass', kind: 'sale', amount: 500, currency: 'usd' };
    http.expectOne('/api/works/' + work.id).flush({
      ...work,
      file: { ...file, display: { howTo: 'Jump with Space' } },
      purchase: { url, offers: [offer] },
    });
    await settle();
    for (const shown of ['A preview', 'Jump with Space', '$5.00'])
      expect(element.textContent).toContain(shown);
    expect(element.querySelector('[data-testid="play"], [data-testid="work-like"]')).toBeNull();
    expect(
      element.querySelector('app-discussion, app-work-boards, app-work-achievements')
    ).toBeNull();
    http
      .expectOne('/api/works/' + work.id + '/previews')
      .flush([{ previewId: 'p-1', preview: 'free', title: 'Try jumping', seconds: 20 }]);
    await settle();
    expect(element.querySelector('app-previews a')?.getAttribute('href')).toContain('preview=free');
    expect(
      element.querySelector('app-save-round, app-similar-works, app-report-button')
    ).toBeTruthy();
    element.querySelector<HTMLButtonElement>('[data-testid="buy"]')!.click();
    expect(login).toHaveBeenCalled();
  });

  it('asks again when somebody else is signed in', async () => {
    const { http, settle, userId } = setup(true);
    await settle();
    http.expectOne('/api/works/' + work.id);
    userId.set('another');
    await settle();
    http.expectOne('/api/works/' + work.id);
  });

  it('offers tips independently and leaves unavailable titles locked', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/works/' + work.id).flush({
      ...work,
      purchase: { url: '', offers: [] },
      tip: {
        url: 'https://accounts.example/marketplace?offer=listing-c',
        offers: [{ kind: 'tip', amount: 300, currency: 'usd' }],
      },
    });
    await settle();
    expect(element.querySelector('[data-testid=buy], [data-testid=play]')).toBeNull();
    expect(element.textContent).toContain('Not on sale right now');
    expect(element.textContent).toContain('Tip the creator $3.00');
    expect(element.querySelector('app-support-link a')?.getAttribute('href')).toContain(
      'offer=listing-c'
    );
  });

  it('sells nothing that couldn’t be played this month', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/works/' + work.id).flush({
      ...work,
      playReturnsAt: '2027-01-01T00:00:00Z',
      purchase: { url: 'https://account.example.com/marketplace', offers: [] },
    });
    await settle();
    expect(element.querySelector('[data-testid="play-paused"]')).toBeTruthy();
    expect(element.querySelector('[data-testid="buy"], [data-testid="play"]')).toBeNull();
  });

  it('shows only the name and notes of a game with mature themes until they are confirmed', async () => {
    const { http, element, settle } = setup(false);
    const notes = { ...work, content: { audience: 'mature', notes: ['Bereavement'] } };
    http
      .expectOne('/api/works/' + work.id)
      .flush({ ...notes, description: undefined, file, requiresAcknowledgement: true });
    await settle();
    expect(element.textContent).toContain('Before you open');
    expect(element.textContent).toContain('Bereavement');
    expect(element.querySelector('app-discussion, app-previews, app-report-button')).toBeNull();
    element.querySelector<HTMLButtonElement>('.btn-primary')!.click();
    const confirmed = http.expectOne(`/api/works/${work.id}/acknowledge`);
    expect(confirmed.request.body).toEqual({ notes: ['Bereavement'] });
    confirmed.flush(null);
    await settle();
    http.expectOne('/api/works/' + work.id).flush(notes);
    await settle();
    expect(element.textContent).toContain('A preview');
    expect(element.textContent).toMatch(/Mature themes\s*· Bereavement/);
  });

  it('lets an operator choose the game for the first page and take it out', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/works/' + work.id).flush({ ...work, featured: false });
    await settle();
    const button = () => element.querySelector<HTMLButtonElement>('[data-testid="feature"]')!;
    expect(button().textContent).toContain('Feature on the first page');
    button().click();
    http.expectOne({ method: 'PUT', url: `/api/works/${work.id}/featured` }).flush(null);
    await settle();
    expect(button().textContent).toContain('Remove from the first page');
    button().click();
    http
      .expectOne({ method: 'DELETE', url: `/api/works/${work.id}/featured` })
      .flush({ code: 'not-found' }, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(button().textContent).toContain('Remove from the first page');
  });

  it('offers the first page to nobody else', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/works/' + work.id).flush({ ...work, featured: null });
    await settle();
    expect(element.querySelector('[data-testid="feature"]')).toBeNull();
  });

  it('links to the publisher’s own page by its host name', async () => {
    const { http, element, settle } = setup(false);
    http
      .expectOne('/api/works/' + work.id)
      .flush({ ...work, supportUrl: 'https://ko-fi.com/moonlit' });
    await settle();
    const link = element.querySelector<HTMLAnchorElement>('app-support-link a')!;
    expect(link.textContent).toBe('Support the creator on ko-fi.com');
    expect(link.href).toBe('https://ko-fi.com/moonlit');
    expect(link.rel).toBe('ugc nofollow noopener noreferrer');
  });

  it.each(['http://ko-fi.com/moonlit', 'javascript:alert(1)', 'nonsense', null])(
    'shows no support link for %s',
    async (supportUrl) => {
      const { http, element, settle } = setup(false);
      http.expectOne('/api/works/' + work.id).flush({ ...work, supportUrl });
      await settle();
      expect(element.querySelector('app-support-link a')).toBeNull();
    }
  );

  it('links directly to published gamelets and shows the signed-in player’s progress', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/works/' + work.id).flush(work);
    await settle();
    http.expectOne('/api/works/' + work.id + '/previews').flush([
      {
        previewId: 'p-1',
        preview: 'blue',
        mode: 'challenge',
        title: 'Blue sky',
        objective: 'Collect rings',
        seconds: 20,
        completed: true,
      },
      {
        previewId: 'p-2',
        preview: 'view',
        mode: 'excerpt',
        title: 'Night air',
        seconds: 15,
        completed: false,
      },
      {
        previewId: 'p-3',
        preview: 'night',
        mode: 'challenge',
        title: 'Night sky',
        objective: 'Beat the clock',
        seconds: 30,
        completed: false,
      },
    ]);
    http.expectOne('/api/works/' + work.id + '/comments').flush({
      comments: 0,
      enabled: true,
      canManage: false,
      items: [],
      nextCursor: null,
    });
    await settle();
    expect(element.querySelector('[data-testid="previews-complete"]')?.textContent).toContain(
      '1 / 2 mastered'
    );
    expect(element.querySelector('app-previews a')?.getAttribute('href')).toBe(
      '/explore?work=test-game&preview=blue'
    );
    expect(element.querySelector('app-discussion')?.textContent).toContain('Shared by Test game');
    element.querySelector<HTMLButtonElement>('[data-testid="work-comments"]')!.click();
    expect(document.activeElement).toBe(element.querySelector('app-discussion'));
  });

  it('follows preview changes, and a private build can be neither reported nor collected', async () => {
    const { query, http, settle, element } = setup(true);
    http.expectOne(`/api/works/${work.id}`).flush(work);
    await settle();
    expect(element.querySelector('app-report-button')).not.toBeNull();
    const collect = `a[href="/collections?mine=true&add=${work.id}"]`;
    expect(element.querySelector(collect)?.textContent?.trim()).toBe('Add to collection');
    query.next(convertToParamMap({ preview: 'true', release: 'r2' }));
    http.expectOne(`/api/works/${work.id}?preview=true`).flush(work);
    await settle();
    expect(element.querySelector('[data-testid="play"]')?.getAttribute('href')).toContain(
      'preview=true&release=r2'
    );
    expect(element.textContent).toContain('Previews share your saves');
    expect(element.querySelector('app-report-button')).toBeNull();
    expect(element.querySelector(collect)).toBeNull();
    query.next(convertToParamMap({}));
    http.expectOne(`/api/works/${work.id}`).flush(work);
    await settle();
    expect(element.querySelector('app-report-button')).not.toBeNull();
  });

  it('offers to sign in to check access to a private build, back to the same address', async () => {
    const { query, http, login, settle, element } = setup(false);
    http.expectOne(`/api/works/${work.id}`).flush(work);
    query.next(convertToParamMap({ preview: 'true', release: 'build-2' }));
    http
      .expectOne(`/api/works/${work.id}?preview=true`)
      .flush(null, { status: 404, statusText: 'Not Found' });
    await settle();
    [...element.querySelectorAll('button')]
      .find((button) => button.textContent?.includes('Sign in'))!
      .click();
    // Without an address, the sign-in returns to the current one, with its query.
    expect(login).toHaveBeenCalledWith();
  });

  it('shows the cover and gallery from the API, fetching private media with credentials', async () => {
    stubObjectUrls();
    const { fixture } = setup(true);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(`/api/works/${work.id}`).flush({
      ...work,
      media: {
        logo: testImage('logo-1', { kind: 'logo', public: false }),
        gallery: [
          testImage('m-1', { public: false }),
          testImage('m-2', { public: false, caption: 'Team only' }),
        ],
      },
    });
    await fixture.whenStable();
    fixture.detectChanges();

    // The first picture is beside the name, the others are below.
    for (const url of ['m-1/full', 'm-2/preview'])
      http.expectOne(`/api/works/g-1/media/${url}`).flush(new Blob(['webp']));
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('.title-picture')!.getAttribute('src')).toMatch(/^blob:/);
    expect(element.querySelector('app-work-logo')).toBeNull();
    const shots = [...element.querySelectorAll('app-work-gallery .shot')];
    expect(shots.map((shot) => shot.getAttribute('aria-label'))).toEqual([
      'Enlarge image: Team only',
    ]);
    expect(shots[0].querySelector('img')!.getAttribute('src')).toMatch(/^blob:/);
  });

  it("shows the game's initials and no gallery without media, and links to the games like it", async () => {
    const { fixture, http } = setup(false);
    http.expectOne(`/api/works/${work.id}`).flush({
      ...work,
      labels: { genre: 'racing', pace: 'slow', multiplayer: true },
      media: { logo: null, gallery: [] },
    });
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('app-work-logo [role="img"]')!.textContent).toBe('TG');
    expect(element.querySelector('app-work-gallery section')).toBeNull();
    const links = [...element.querySelectorAll('app-title-line a')];
    expect(links.map((link) => [link.textContent?.trim(), link.getAttribute('href')])).toEqual([
      ['Artifact', '/artifacts'],
      ['Racing', '/artifacts?label=genre:racing'],
    ]);
  });

  it('shows who publishes it, how to play, and what is new', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne(`/api/works/${work.id}`).flush({
      ...work,
      media: { logo: null, gallery: [] },
      maker: { id: 'ws_1', kind: 'team', handle: 'moonlit', name: 'Moonlit', picture: null },
      releasedAt: '2026-12-09T12:00:00Z',
      plays: 1500,
      file: {
        ...file,
        display: { howTo: 'Arrow keys move.\nSpace jumps.' },
        changes: 'Two new levels.\n<b>Faster</b> loading.',
      },
    });
    await settle();
    const maker = element.querySelector('[data-testid="work-maker"] a')!;
    expect(maker.textContent).toContain('Moonlit @moonlit');
    expect(maker.getAttribute('href')).toBe('/u/moonlit');
    const facts = [...element.querySelectorAll('[data-testid="work-facts"] div')].map((fact) => [
      fact.querySelector('dt')!.textContent?.trim(),
      fact.querySelector('dd')!.textContent?.trim(),
    ]);
    expect(facts).toEqual([
      ['Opens', '1.5K'],
      ['Latest release', 'December 9, 2026'],
    ]);
    expect(element.querySelector('[data-testid="work-controls"]')!.textContent?.trim()).toBe(
      'Arrow keys move.\nSpace jumps.'
    );
    expect(element.querySelector('#release-notes')!.textContent?.trim()).toBe(
      "What's new in 1.2.0"
    );
    const notes = element.querySelector('[data-testid="work-release-notes"]')!;
    expect(notes.textContent?.trim()).toBe('Two new levels.\n<b>Faster</b> loading.');
    expect(notes.querySelector('b')).toBeNull();
  });

  it('shows nothing of a title without a file but its name', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne(`/api/works/${work.id}`).flush({ ...work, maker: null, releasedAt: null });
    await settle();
    for (const part of ['maker', 'facts', 'controls', 'release-notes', 'statement', 'chapters'])
      expect(element.querySelector(`[data-testid="work-${part}"]`), part).toBeNull();
    expect(element.querySelector('[data-testid="download"]')).toBeNull();
  });

  it('is in the language of the page where the file has it, and says so to a screen reader', async () => {
    document.documentElement.lang = 'de';
    try {
      const { http, element, settle } = setup(false);
      const translations = { de: { title: 'Testspiel', description: 'Eine Probe' } };
      http
        .expectOne(`/api/works/${work.id}`)
        .flush({ ...work, file: { ...file, language: 'en', translations } });
      await settle();
      const heading = element.querySelector('h1')!;
      expect(heading.textContent?.trim()).toBe('Testspiel');
      expect(heading.lang).toBe('de');
      expect(element.querySelector('.title-lead')!.textContent?.trim()).toBe('Eine Probe');
    } finally {
      document.documentElement.lang = 'en';
    }
  });

  it('speaks of progress only where a work keeps some', async () => {
    const { element, http, params, settle } = setup(false);
    http.expectOne(`/api/works/${work.id}`).flush({ ...work, file });
    await settle();
    expect(element.textContent).not.toContain('save your progress');
    params.next(convertToParamMap({ workId: 'other' }));
    http
      .expectOne('/api/works/other')
      .flush({ ...work, id: 'other', file: { ...file, uses: ['saves'] } });
    await settle();
    expect(element.textContent).toContain('Sign in to save your progress across devices.');
  });

  it('reads the scoreboards again once the person’s name may be on them', async () => {
    const { element, http, settle } = setup(true);
    http.expectOne(`/api/works/${work.id}`).flush({ ...work, file: { ...file, uses: ['scores'] } });
    await settle();
    http.expectOne(`/api/works/${work.id}/scores`).flush([]);
    element.querySelector<HTMLInputElement>('[data-testid="name-for-work"]')!.click();
    http.expectOne(`/api/works/${work.id}/name`).flush({ shown: true });
    await settle();
    http.expectOne(`/api/works/${work.id}/scores`).flush([]);
  });

  it('likes the game and takes the like back', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne(`/api/works/${work.id}`).flush({ ...work, likes: 2, liked: false });
    await settle();
    const like = element.querySelector<HTMLButtonElement>('[data-testid="work-like"]')!;
    expect(like.getAttribute('aria-pressed')).toBe('false');
    expect(like.textContent?.replace(/\s+/g, ' ').trim()).toBe('Like 2 likes');

    like.click();
    const put = http.expectOne(`/api/works/${work.id}/like`);
    expect(put.request.method).toBe('PUT');
    put.flush({ liked: true, likes: 3 });
    await settle();
    expect(like.getAttribute('aria-pressed')).toBe('true');
    expect(like.textContent?.replace(/\s+/g, ' ').trim()).toBe('Liked 3 likes');

    like.click();
    const remove = http.expectOne(`/api/works/${work.id}/like`);
    expect(remove.request.method).toBe('DELETE');
    remove.flush({ liked: false, likes: 2 });
    await settle();
    expect(like.getAttribute('aria-pressed')).toBe('false');

    like.click();
    http
      .expectOne(`/api/works/${work.id}/like`)
      .flush({ code: 'rate-limited' }, { status: 429, statusText: 'Too Many Requests' });
    await settle();
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('Please wait a moment');
    expect(like.getAttribute('aria-pressed')).toBe('false');
  });

  it('asks a signed-out player to sign in to like', async () => {
    const { http, element, login, settle } = setup(false);
    http.expectOne(`/api/works/${work.id}`).flush({ ...work, likes: 0, liked: null });
    await settle();
    const like = element.querySelector<HTMLButtonElement>('[data-testid="work-like"]')!;
    expect(like.hasAttribute('aria-pressed')).toBe(false);
    like.click();
    expect(login).toHaveBeenCalledOnce();
  });

  it('says that play is paused, and when it returns', async () => {
    const { http, element, settle } = setup(false);
    http
      .expectOne(`/api/works/${work.id}`)
      .flush({ ...work, playReturnsAt: '2027-01-01T00:00:00+00:00' });
    await settle();
    expect(element.querySelector('[data-testid="play-paused"]')!.textContent).toContain(
      'Access is paused until January 1.'
    );
    expect(element.querySelector('[data-testid="play"]')).toBeNull();
  });

  it('says that a game everyone could play is offline, and suggests others', async () => {
    const { http, element, settle } = setup(false);
    http
      .expectOne(`/api/works/${work.id}`)
      .flush({ code: 'title-offline' }, { status: 404, statusText: 'Not Found' });
    await settle();
    http
      .expectOne(`/api/works/${work.id}/similar`)
      .flush([{ id: 'other', slug: 'other', title: 'Moonstack', description: '' }]);
    await settle();
    expect(element.textContent).toContain('This title is offline');
    expect(element.textContent).not.toContain('Sign in to check access');
    expect(element.querySelector('[data-testid="similar-works"] a')!.getAttribute('href')).toBe(
      '/artifacts/other'
    );
  });

  it('shows more games like it, and opens one on the same page', async () => {
    const { http, element, params, settle } = setup(true);
    http.expectOne(`/api/works/${work.id}`).flush({ ...work, labels: { genre: 'puzzle' } });
    await settle();
    http.expectOne(`/api/works/${work.id}/similar`).flush([
      { id: 'other', slug: 'other', title: 'Moonstack', description: '' },
      {
        id: 'third',
        slug: 'third',
        title: 'Hushlight',
        description: '',
        labels: { genre: 'puzzle' },
      },
    ]);
    await settle();
    const similar = element.querySelector('[data-testid="similar-works"]')!;
    expect(
      [...similar.querySelectorAll('app-title-tile')].map((tile) => [
        tile.querySelector('a')!.getAttribute('href'),
        tile.querySelector('h3')!.textContent?.trim(),
        tile.querySelector('.tile-line')?.textContent?.trim(),
      ])
    ).toEqual([
      ['/artifacts/other', 'Moonstack', undefined],
      ['/artifacts/third', 'Hushlight', 'Puzzle'],
    ]);

    params.next(convertToParamMap({ workId: 'other' }));
    await settle();
    http.expectOne('/api/works/other').flush({ ...work, id: 'other', title: 'Moonstack' });
    await settle();
    expect(element.querySelector('h1')!.textContent?.trim()).toBe('Moonstack');
    expect(element.querySelector('[data-testid="similar-works"]')).toBeNull();
  });
});
