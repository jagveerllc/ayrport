import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthService } from '@jagveerllc/platform/auth';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { GameDetailPage } from './game-detail.page';
import { stubObjectUrls, testImage } from './media.testing';

const game = { id: 'test-game', slug: 'test-game', title: 'Test game', description: 'A preview' };

afterEach(() => {
  const http = TestBed.inject(HttpTestingController);
  // The game page's scoreboards and achievements have their own tests (game-boards.spec.ts,
  // game-achievements.spec.ts).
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
  for (const request of http.match((r) => r.url.endsWith('/gamelets'))) {
    if (!request.cancelled) request.flush([]);
  }
  for (const request of http.match((r) => r.url.endsWith('/comments')))
    request.flush({ items: [], nextCursor: null, comments: 0, enabled: true, canManage: false });
  http.verify();
});

/** The page for `gameId`, with a player signed in or not; `params` moves it to another game. */
function setup(signedIn: boolean, gameId = game.id) {
  const query = new BehaviorSubject(convertToParamMap({}));
  const params = new BehaviorSubject(convertToParamMap({ gameId }));
  const login = vi.fn();
  const userId = signal<string | null>(signedIn ? 'member' : null);
  TestBed.configureTestingModule({
    imports: [GameDetailPage],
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
            paramMap: convertToParamMap({ gameId }),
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
  const fixture = TestBed.createComponent(GameDetailPage);
  fixture.detectChanges();
  const http = TestBed.inject(HttpTestingController);
  const element = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await fixture.whenStable();
    fixture.detectChanges();
  };
  return { fixture, http, element, params, query, login, userId, settle };
}

describe('GameDetailPage', () => {
  it('uses the release action and links each category back to discovery', async () => {
    const { http, element, settle } = setup(false);
    http.expectOne('/api/games/test-game').flush({
      ...game,
      artifact: { action: 'read', categories: ['short-story', 'illustration'] },
    });
    await settle();
    const button = element.querySelector('[data-testid="play"]')!;
    expect(button.textContent).toContain('Read');
    expect(button.getAttribute('href')).toBe('/artifacts/test-game/open');
    const tags = element.querySelectorAll('[data-testid="game-tags"] a');
    expect(Array.from(tags, (a) => a.getAttribute('href'))).toEqual([
      '/artifacts?category=short-story',
      '/artifacts?category=illustration',
    ]);
  });

  it('shows a game that has to be bought with its price, and asks for nothing that comes with playing it', async () => {
    const { http, element, settle, login } = setup(false);
    const url = 'https://account.example.com/marketplace?product=ayrport&resource=winter-pass';
    const offer = { label: 'Winter pass', kind: 'sale', amount: 500, currency: 'usd' };
    http
      .expectOne('/api/games/' + game.id)
      .flush({ ...game, controls: 'Jump with Space', purchase: { url, offers: [offer] } });
    await settle();
    for (const shown of ['A preview', 'Jump with Space', '$5.00'])
      expect(element.textContent).toContain(shown);
    expect(element.querySelector('[data-testid="play"], [data-testid="game-like"]')).toBeNull();
    expect(
      element.querySelector('app-discussion, app-game-boards, app-game-achievements')
    ).toBeNull();
    http
      .expectOne('/api/games/' + game.id + '/gamelets')
      .flush([{ gameletId: 'free', title: 'Try jumping', durationSeconds: 20 }]);
    await settle();
    expect(element.querySelector('app-gamelets a')?.getAttribute('href')).toContain('gamelet=free');
    expect(
      element.querySelector('app-save-round, app-similar-games, app-report-button')
    ).toBeTruthy();
    element.querySelector<HTMLButtonElement>('[data-testid="buy"]')!.click();
    expect(login).toHaveBeenCalled();
  });

  it('asks again when somebody else is signed in', async () => {
    const { http, settle, userId } = setup(true);
    await settle();
    http.expectOne('/api/games/' + game.id);
    userId.set('another');
    await settle();
    http.expectOne('/api/games/' + game.id);
  });

  it('offers tips independently and leaves unavailable titles locked', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/games/' + game.id).flush({
      ...game,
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
    http.expectOne('/api/games/' + game.id).flush({
      ...game,
      playReturnsAt: '2027-01-01T00:00:00Z',
      purchase: { url: 'https://account.example.com/marketplace', offers: [] },
    });
    await settle();
    expect(element.querySelector('[data-testid="play-paused"]')).toBeTruthy();
    expect(element.querySelector('[data-testid="buy"], [data-testid="play"]')).toBeNull();
  });

  it('shows only the name and notes of a game with mature themes until they are confirmed', async () => {
    const { http, element, settle } = setup(false);
    const notes = { ...game, suitability: 'mature', contentNotes: 'Bereavement' };
    http
      .expectOne('/api/games/' + game.id)
      .flush({ ...notes, description: '', requiresAcknowledgement: true });
    await settle();
    expect(element.textContent).toContain('Before you open');
    expect(element.textContent).toContain('Bereavement');
    expect(element.querySelector('app-discussion, app-gamelets, app-report-button')).toBeNull();
    element.querySelector<HTMLButtonElement>('.btn-primary')!.click();
    const confirmed = http.expectOne(`/api/games/${game.id}/acknowledge`);
    expect(confirmed.request.body).toEqual({ contentNotes: 'Bereavement' });
    confirmed.flush(null);
    await settle();
    http.expectOne('/api/games/' + game.id).flush(notes);
    await settle();
    expect(element.textContent).toContain('A preview');
    expect(element.textContent).toMatch(/Mature themes\s*· Bereavement/);
  });

  it('lets an operator choose the game for the first page and take it out', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/games/' + game.id).flush({ ...game, featured: false });
    await settle();
    const button = () => element.querySelector<HTMLButtonElement>('[data-testid="feature"]')!;
    expect(button().textContent).toContain('Feature on the first page');
    button().click();
    http.expectOne({ method: 'PUT', url: `/api/games/${game.id}/featured` }).flush(null);
    await settle();
    expect(button().textContent).toContain('Remove from the first page');
    button().click();
    http
      .expectOne({ method: 'DELETE', url: `/api/games/${game.id}/featured` })
      .flush({ code: 'not-found' }, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(button().textContent).toContain('Remove from the first page');
  });

  it('offers the first page to nobody else', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/games/' + game.id).flush({ ...game, featured: null });
    await settle();
    expect(element.querySelector('[data-testid="feature"]')).toBeNull();
  });

  it('links to the publisher’s own page by its host name', async () => {
    const { http, element, settle } = setup(false);
    http
      .expectOne('/api/games/' + game.id)
      .flush({ ...game, supportUrl: 'https://ko-fi.com/moonlit' });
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
      http.expectOne('/api/games/' + game.id).flush({ ...game, supportUrl });
      await settle();
      expect(element.querySelector('app-support-link a')).toBeNull();
    }
  );

  it('links directly to published gamelets and shows the signed-in player’s progress', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne('/api/games/' + game.id).flush(game);
    await settle();
    http.expectOne('/api/games/' + game.id + '/gamelets').flush([
      {
        gameletId: 'blue',
        mode: 'challenge',
        title: 'Blue sky',
        objective: 'Collect rings',
        durationSeconds: 20,
        completed: true,
      },
      {
        gameletId: 'view',
        mode: 'view',
        title: 'Night air',
        durationSeconds: 15,
        completed: false,
      },
      {
        gameletId: 'night',
        mode: 'challenge',
        title: 'Night sky',
        objective: 'Beat the clock',
        durationSeconds: 30,
        completed: false,
      },
    ]);
    http.expectOne('/api/games/' + game.id + '/comments').flush({
      comments: 0,
      enabled: true,
      canManage: false,
      items: [],
      nextCursor: null,
    });
    await settle();
    expect(element.querySelector('[data-testid="gamelets-complete"]')?.textContent).toContain(
      '1 / 2 mastered'
    );
    expect(element.querySelector('app-gamelets a')?.getAttribute('href')).toBe(
      '/explore?game=test-game&gamelet=blue'
    );
    expect(element.querySelector('app-discussion')?.textContent).toContain('Shared by Test game');
    element.querySelector<HTMLButtonElement>('[data-testid="game-comments"]')!.click();
    expect(document.activeElement).toBe(element.querySelector('app-discussion'));
  });

  it('follows preview changes, and a private build can be neither reported nor collected', async () => {
    const { query, http, settle, element } = setup(true);
    http.expectOne(`/api/games/${game.id}`).flush(game);
    await settle();
    expect(element.querySelector('app-report-button')).not.toBeNull();
    const collect = `a[href="/collections?mine=true&add=${game.id}"]`;
    expect(element.querySelector(collect)?.textContent?.trim()).toBe('Add to collection');
    query.next(convertToParamMap({ preview: 'true', release: 'r2' }));
    http.expectOne(`/api/games/${game.id}?preview=true`).flush(game);
    await settle();
    expect(element.querySelector('[data-testid="play"]')?.getAttribute('href')).toContain(
      'preview=true&release=r2'
    );
    expect(element.textContent).toContain('Previews share your saves');
    expect(element.querySelector('app-report-button')).toBeNull();
    expect(element.querySelector(collect)).toBeNull();
    query.next(convertToParamMap({}));
    http.expectOne(`/api/games/${game.id}`).flush(game);
    await settle();
    expect(element.querySelector('app-report-button')).not.toBeNull();
  });

  it('offers to sign in to check access to a private build, back to the same address', async () => {
    const { query, http, login, settle, element } = setup(false);
    http.expectOne(`/api/games/${game.id}`).flush(game);
    query.next(convertToParamMap({ preview: 'true', release: 'build-2' }));
    http
      .expectOne(`/api/games/${game.id}?preview=true`)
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
    http.expectOne(`/api/games/${game.id}`).flush({
      ...game,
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
      http.expectOne(`/api/games/g-1/media/${url}`).flush(new Blob(['webp']));
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('.title-picture')!.getAttribute('src')).toMatch(/^blob:/);
    expect(element.querySelector('app-game-logo')).toBeNull();
    const shots = [...element.querySelectorAll('app-game-gallery .shot')];
    expect(shots.map((shot) => shot.getAttribute('aria-label'))).toEqual([
      'Enlarge image: Team only',
    ]);
    expect(shots[0].querySelector('img')!.getAttribute('src')).toMatch(/^blob:/);
  });

  it("shows the game's initials and no gallery without media, and links to the games like it", async () => {
    const { fixture, http } = setup(false);
    http.expectOne(`/api/games/${game.id}`).flush({
      ...game,
      labels: { genre: 'racing', pace: 'slow', multiplayer: true },
      media: { logo: null, gallery: [] },
    });
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('app-game-logo [role="img"]')!.textContent).toBe('TG');
    expect(element.querySelector('app-game-gallery section')).toBeNull();
    const links = [...element.querySelectorAll('app-title-line a')];
    expect(links.map((link) => [link.textContent?.trim(), link.getAttribute('href')])).toEqual([
      ['Artifact', '/artifacts'],
      ['Racing', '/artifacts?label=genre:racing'],
    ]);
  });

  it('shows who made it, how to play, the devices, phone support and the release', async () => {
    const { fixture } = setup(true);
    TestBed.inject(HttpTestingController)
      .expectOne(`/api/games/${game.id}`)
      .flush({
        ...game,
        media: { logo: null, gallery: [] },
        maker: { id: 'ws_1', kind: 'team', handle: 'moonlit', name: 'Moonlit', picture: null },
        controls: 'Arrow keys move.\nSpace jumps.',
        inputDevices: ['touch', 'keyboard', 'joystick'],
        mobileFriendly: true,
        releasedAt: '2026-12-09T12:00:00Z',
        plays: 1500,
        release: { version: '1.2.0', notes: 'Two new levels.\nFaster loading.' },
      });
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const maker = element.querySelector('[data-testid="game-maker"] a')!;
    expect(maker.textContent).toContain('Moonlit @moonlit');
    expect(maker.getAttribute('href')).toBe('/u/moonlit');
    const facts = [...element.querySelectorAll('[data-testid="game-facts"] div')].map((fact) => [
      fact.querySelector('dt')!.textContent?.trim(),
      fact.querySelector('dd')!.textContent?.trim(),
    ]);
    expect(facts).toEqual([
      ['Opens', '1.5K'],
      ['Controls', 'Keyboard, Touch'],
      ['Phones', 'Works on phones'],
      ['Version', '1.2.0'],
      ['Latest release', 'December 9, 2026'],
    ]);
    expect(element.querySelector('[data-testid="game-controls"]')!.textContent?.trim()).toBe(
      'Arrow keys move.\nSpace jumps.'
    );
    expect(element.querySelector('#release-notes')!.textContent?.trim()).toBe(
      "What's new in 1.2.0"
    );
    expect(element.querySelector('[data-testid="game-release-notes"]')!.textContent?.trim()).toBe(
      'Two new levels.\nFaster loading.'
    );
  });

  it("shows a release's notes without a version under a plain heading", async () => {
    const { http, element, settle } = setup(true);
    http
      .expectOne(`/api/games/${game.id}`)
      .flush({ ...game, release: { version: null, notes: '<b>Bold</b> claims' } });
    await settle();
    expect(element.querySelector('[data-testid="game-facts"]')).toBeNull();
    expect(element.querySelector('#release-notes')!.textContent?.trim()).toBe("What's new");
    const notes = element.querySelector('[data-testid="game-release-notes"]')!;
    expect(notes.textContent?.trim()).toBe('<b>Bold</b> claims');
    expect(notes.querySelector('b')).toBeNull();
  });

  it('shows no facts or how to play when the publisher gave none', async () => {
    const { fixture } = setup(true);
    TestBed.inject(HttpTestingController)
      .expectOne(`/api/games/${game.id}`)
      .flush({
        ...game,
        maker: null,
        controls: '',
        inputDevices: [],
        releasedAt: null,
        release: null,
      });
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('[data-testid="game-maker"]')).toBeNull();
    expect(element.querySelector('[data-testid="game-facts"]')).toBeNull();
    expect(element.querySelector('[data-testid="game-controls"]')).toBeNull();
    expect(element.querySelector('[data-testid="game-release-notes"]')).toBeNull();
  });

  it('likes the game and takes the like back', async () => {
    const { http, element, settle } = setup(true);
    http.expectOne(`/api/games/${game.id}`).flush({ ...game, likes: 2, liked: false });
    await settle();
    const like = element.querySelector<HTMLButtonElement>('[data-testid="game-like"]')!;
    expect(like.getAttribute('aria-pressed')).toBe('false');
    expect(like.textContent?.replace(/\s+/g, ' ').trim()).toBe('Like 2 likes');

    like.click();
    const put = http.expectOne(`/api/games/${game.id}/like`);
    expect(put.request.method).toBe('PUT');
    put.flush({ liked: true, likes: 3 });
    await settle();
    expect(like.getAttribute('aria-pressed')).toBe('true');
    expect(like.textContent?.replace(/\s+/g, ' ').trim()).toBe('Liked 3 likes');

    like.click();
    const remove = http.expectOne(`/api/games/${game.id}/like`);
    expect(remove.request.method).toBe('DELETE');
    remove.flush({ liked: false, likes: 2 });
    await settle();
    expect(like.getAttribute('aria-pressed')).toBe('false');

    like.click();
    http
      .expectOne(`/api/games/${game.id}/like`)
      .flush({ code: 'rate-limited' }, { status: 429, statusText: 'Too Many Requests' });
    await settle();
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('Please wait a moment');
    expect(like.getAttribute('aria-pressed')).toBe('false');
  });

  it('asks a signed-out player to sign in to like', async () => {
    const { http, element, login, settle } = setup(false);
    http.expectOne(`/api/games/${game.id}`).flush({ ...game, likes: 0, liked: null });
    await settle();
    const like = element.querySelector<HTMLButtonElement>('[data-testid="game-like"]')!;
    expect(like.hasAttribute('aria-pressed')).toBe(false);
    like.click();
    expect(login).toHaveBeenCalledOnce();
  });

  it('says that play is paused, and when it returns', async () => {
    const { http, element, settle } = setup(false);
    http
      .expectOne(`/api/games/${game.id}`)
      .flush({ ...game, playReturnsAt: '2027-01-01T00:00:00+00:00' });
    await settle();
    expect(element.querySelector('[data-testid="play-paused"]')!.textContent).toContain(
      'Access is paused until January 1.'
    );
    expect(element.querySelector('a[href$="/play"]')).toBeNull();
  });

  it('says that a game everyone could play is offline, and suggests others', async () => {
    const { http, element, settle } = setup(false);
    http
      .expectOne(`/api/games/${game.id}`)
      .flush({ code: 'title-offline' }, { status: 404, statusText: 'Not Found' });
    await settle();
    http
      .expectOne(`/api/games/${game.id}/similar`)
      .flush([{ id: 'other', slug: 'other', title: 'Moonstack', description: '' }]);
    await settle();
    expect(element.textContent).toContain('This title is offline');
    expect(element.textContent).not.toContain('Sign in to check access');
    expect(element.querySelector('[data-testid="similar-games"] a')!.getAttribute('href')).toBe(
      '/artifacts/other'
    );
  });

  it('shows more games like it, and opens one on the same page', async () => {
    const { http, element, params, settle } = setup(true);
    http.expectOne(`/api/games/${game.id}`).flush({ ...game, labels: { genre: 'puzzle' } });
    await settle();
    http.expectOne(`/api/games/${game.id}/similar`).flush([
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
    const similar = element.querySelector('[data-testid="similar-games"]')!;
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

    params.next(convertToParamMap({ gameId: 'other' }));
    await settle();
    http.expectOne('/api/games/other').flush({ ...game, id: 'other', title: 'Moonstack' });
    await settle();
    expect(element.querySelector('h1')!.textContent?.trim()).toBe('Moonstack');
    expect(element.querySelector('[data-testid="similar-games"]')).toBeNull();
  });
});
