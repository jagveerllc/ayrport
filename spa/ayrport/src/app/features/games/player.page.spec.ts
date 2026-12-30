import { BrowserActions } from '@jagveerllc/platform/measurement';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { SKIP_ERROR_TOAST } from '@jagveerllc/platform/http';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthService } from '@jagveerllc/platform/auth';
import { LinkSharing } from '@jagveerllc/platform/ui';
import { AutosaveStore } from '@/core/autosave-store';
import { provideTestInstance } from '@/core/instance.testing';
import { type LaunchResponse, prepareEmbedUrl } from '@/core/player-bridge';
import type { GameCard } from './game-card';
import { stubObjectUrls, testImage } from './media.testing';
import { PlayPage } from './player.page';

const game: GameCard = {
  kind: 'game',
  id: 'test-game',
  slug: 'test-game',
  title: 'Test game',
  description: 'A preview',
};
const launch: LaunchResponse = {
  embedUrl: 'https://game.example.net/__launch#ticket=opaque-ticket',
  contentOrigin: 'https://game.example.net',
  bridgeNonce: '1234567890abcdef1234567890abcdef',
  expiresAt: '2030-01-01T00:00:00Z',
  canSave: true,
};
const fullscreenProperties = new Map(
  ['fullscreenElement', 'exitFullscreen'].map((key) => [
    key,
    Object.getOwnPropertyDescriptor(document, key),
  ])
);

/** The page asks for the launch a few steps after its game's details, whatever the test's clock does. */
async function settled(): Promise<void> {
  for (let step = 0; step < 10; step++) await Promise.resolve();
}

function setup(
  preview = true,
  release?: string,
  room?: string,
  extra: Record<string, string> = {}
) {
  const isAuthenticated = signal(true);
  const userId = signal('member');
  const login = vi.fn();
  TestBed.configureTestingModule({
    imports: [PlayPage],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideTestInstance(),
      {
        provide: ActivatedRoute,
        useValue: {
          snapshot: {
            paramMap: convertToParamMap({ gameId: game.id }),
            queryParamMap: convertToParamMap({
              ...extra,
              ...(preview ? { preview: 'true' } : {}),
              ...(release ? { release } : {}),
              ...(room ? { room } : {}),
            }),
          },
        },
      },
      {
        provide: AuthService,
        useValue: { loading: signal(false), isAuthenticated, userId, login },
      },
    ],
  });
  const fixture = TestBed.createComponent(PlayPage);
  fixture.detectChanges();
  const frame = (fixture.nativeElement as HTMLElement).querySelector('iframe')!;
  const replace = vi.fn();
  const postMessage = vi.fn();
  Object.defineProperty(frame, 'contentWindow', {
    value: { location: { replace }, postMessage },
    configurable: true,
  });
  return {
    fixture,
    frame,
    replace,
    postMessage,
    isAuthenticated,
    userId,
    login,
    http: TestBed.inject(HttpTestingController),
    query: preview ? '?preview=true' : '',
  };
}

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  const http = TestBed.inject(HttpTestingController);
  http.verify();
  for (const [key, descriptor] of fullscreenProperties) {
    if (descriptor) Object.defineProperty(document, key, descriptor);
    else Reflect.deleteProperty(document, key);
  }
});

describe('PlayPage content notice', () => {
  it('starts a game with mature themes once its notes are confirmed', async () => {
    const player = setup(false);
    const page = player.fixture.nativeElement as HTMLElement;
    const notes = { ...game, suitability: 'mature', contentNotes: 'Bereavement' };
    player.http
      .expectOne(`/api/games/${game.id}`)
      .flush({ ...notes, requiresAcknowledgement: true });
    await player.fixture.whenStable();
    player.fixture.detectChanges();
    expect(page.querySelector('h1')!.textContent).toContain('Test game');
    expect(page.textContent).toContain('Bereavement');
    [...page.querySelectorAll('button')]
      .find((b) => b.textContent.includes('Show this artifact'))!
      .click();
    player.http.expectOne(`/api/games/${game.id}/acknowledge`).flush(null);
    await settled();
    player.http.expectOne(`/api/games/${game.id}`).flush(notes);
    await vi.waitFor(() => player.http.expectOne(`/api/games/${game.id}/launch`).flush(launch));
    player.fixture.detectChanges();
    expect(page.textContent).not.toContain('Bereavement');
  });
});

describe('PlayPage of a game that has to be bought', () => {
  it('goes to its page, which has the price, and launches nothing', async () => {
    const { http } = setup(false);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    http.expectOne('/api/games/test-game').flush({
      ...game,
      purchase: { url: 'https://account.example.com/marketplace', offers: [] },
    });
    await settled();
    expect(navigate).toHaveBeenCalledWith(['/artifacts', 'test-game'], { replaceUrl: true });
    http.expectNone((request) => request.url.endsWith('/launch'));
  });
});

describe('PlayPage release previews', () => {
  it("launches the release an editor chose to preview, and says players don't have it", async () => {
    const player = setup(true, 'release-2');
    player.http.expectOne(`/api/games/${game.id}?preview=true`).flush(game);
    await settled();
    player.http
      .expectOne(`/api/games/${game.id}/launch?preview=true&release=release-2`)
      .flush(launch);
    await player.fixture.whenStable();
    player.fixture.detectChanges();

    const note = (player.fixture.nativeElement as HTMLElement).querySelector(
      '[data-testid="preview-release"]'
    );
    const page = player.fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Previews share your saves');
    expect(
      [...page.querySelectorAll('a')]
        .find((a) => a.textContent.trim() === 'Artifact details')
        ?.getAttribute('href')
    ).toContain('preview=true&release=release-2');
    expect(note?.textContent).toContain('They play the live one');
  });

  it('ignores a release outside a preview: players get the active release', async () => {
    const player = setup(false, 'release-2');
    player.http.expectOne(`/api/games/${game.id}`).flush(game);
    await settled();
    player.http.expectOne(`/api/games/${game.id}/launch`).flush(launch);
    await player.fixture.whenStable();
    player.fixture.detectChanges();

    expect(
      (player.fixture.nativeElement as HTMLElement).querySelector('[data-testid="preview-release"]')
    ).toBeNull();
  });
});

async function startPlayer(guest = false, room?: string) {
  const player = setup(!guest, undefined, room);
  player.isAuthenticated.set(!guest);
  player.http.expectOne(`/api/games/${game.id}${player.query}`).flush(game);
  await settled();
  player.http
    .expectOne(`/api/games/${game.id}/launch${player.query}`)
    .flush({ ...launch, canSave: !guest });
  await player.fixture.whenStable();
  Object.defineProperty(player.frame, 'contentDocument', { value: null });
  player.frame.dispatchEvent(new Event('load'));
  await player.fixture.whenStable();
  return player;
}

describe('player comments', () => {
  it('opens the discussion from the phone controls without recreating the iframe', async () => {
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }))
    );
    const { http, frame, fixture, replace } = await startPlayer(true);
    const page = fixture.nativeElement as HTMLElement;
    page.querySelector<HTMLButtonElement>('.player-tab')!.click();
    await fixture.whenStable();
    page.querySelector<HTMLButtonElement>('[aria-label="Comments"]')!.click();
    await fixture.whenStable();
    http.expectOne('/api/games/' + game.id + '/comments').flush({
      comments: 0,
      enabled: true,
      canManage: false,
      items: [],
      nextCursor: null,
    });
    await fixture.whenStable();
    expect(page.querySelector('app-discussion')).not.toBeNull();
    expect(frame.hasAttribute('inert')).toBe(true);
    page.querySelector<HTMLButtonElement>('[aria-label="Close"]')!.click();
    await fixture.whenStable();
    expect(page.querySelector('app-discussion')).toBeNull();
    expect(page.querySelector('iframe')).toBe(frame);
    expect(replace).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(frame);
  });

  it('omits comments during a private preview', async () => {
    const { fixture } = await startPlayer();
    expect(fixture.nativeElement.querySelector('[aria-label="Comments"]')).toBeNull();
  });
});

describe('player fullscreen', () => {
  it('enters and leaves fullscreen without replacing or relaunching the game', async () => {
    const { fixture, frame, replace } = await startPlayer();
    const surface = frame.parentElement!;
    let fullscreenElement: Element | null = null;
    Object.defineProperty(document, 'fullscreenElement', {
      configurable: true,
      get: () => fullscreenElement,
    });
    const requestFullscreen = vi.fn(async () => {
      fullscreenElement = surface;
      document.dispatchEvent(new Event('fullscreenchange'));
    });
    const exitFullscreen = vi.fn(async () => {
      fullscreenElement = null;
      document.dispatchEvent(new Event('fullscreenchange'));
    });
    Object.defineProperty(surface, 'requestFullscreen', { value: requestFullscreen });
    Object.defineProperty(document, 'exitFullscreen', {
      configurable: true,
      value: exitFullscreen,
    });
    const enter = (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>(
      '.player-heading button'
    )!;
    expect(enter.disabled).toBe(false);
    enter.click();
    await fixture.whenStable();
    expect(requestFullscreen).toHaveBeenCalledOnce();
    const exit = surface.querySelector<HTMLButtonElement>('button')!;
    expect(exit.textContent).toContain('Exit fullscreen');
    expect(exit.closest('.player-toolbar')?.textContent).toContain(game.title);
    exit.click();
    await fixture.whenStable();
    expect(exitFullscreen).toHaveBeenCalledOnce();
    expect(surface.querySelector('button')).toBeNull();

    enter.click();
    await fixture.whenStable();
    // Browsers also leave fullscreen independently, such as when the player presses Esc.
    fullscreenElement = null;
    document.dispatchEvent(new Event('fullscreenchange'));
    await fixture.whenStable();
    expect(surface.querySelector('button')).toBeNull();
    expect(surface.querySelector('iframe')).toBe(frame);
    expect(frame.classList.contains('opacity-0')).toBe(false);
    expect(replace).toHaveBeenCalledTimes(1);
  });

  it('fills the window instead when the browser rejects fullscreen', async () => {
    const { fixture, frame, replace } = await startPlayer();
    const surface = frame.parentElement!;
    Object.defineProperty(surface, 'requestFullscreen', {
      value: vi.fn().mockRejectedValue(new Error('Not permitted')),
    });
    fixture.nativeElement.querySelector('.player-heading button').click();
    await fixture.whenStable();
    expect(surface.classList.contains('game-player-maximized')).toBe(true);
    expect(document.documentElement.classList.contains('player-maximized')).toBe(true);
    expect(fixture.nativeElement.querySelector('[role="alert"]')).toBeNull();
    expect(document.activeElement).toBe(frame);
    expect(fixture.nativeElement.querySelector('iframe')).toBe(frame);
    expect(replace).toHaveBeenCalledTimes(1);

    const exit = surface.querySelector<HTMLButtonElement>('button')!;
    expect(exit.textContent).toContain('Exit fullscreen');
    exit.click();
    await fixture.whenStable();
    expect(surface.classList.contains('game-player-maximized')).toBe(false);
    expect(document.documentElement.classList.contains('player-maximized')).toBe(false);
    expect(document.activeElement).toBe(frame);
  });

  it('fills the window where the Fullscreen API is missing, until Esc', async () => {
    const { fixture, frame } = await startPlayer();
    const surface = frame.parentElement!;
    Object.defineProperty(surface, 'requestFullscreen', { value: undefined });
    fixture.nativeElement.querySelector('.player-heading button').click();
    await fixture.whenStable();
    expect(surface.classList.contains('game-player-maximized')).toBe(true);

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await fixture.whenStable();
    expect(surface.classList.contains('game-player-maximized')).toBe(false);
    expect(document.documentElement.classList.contains('player-maximized')).toBe(false);
  });

  it('stops filling the window when the player leaves the page', async () => {
    const { fixture, frame } = await startPlayer();
    Object.defineProperty(frame.parentElement!, 'requestFullscreen', { value: undefined });
    fixture.nativeElement.querySelector('.player-heading button').click();
    await fixture.whenStable();
    fixture.destroy();
    expect(document.documentElement.classList.contains('player-maximized')).toBe(false);
  });

  it('ignores a delayed fullscreen rejection after the player signs out', async () => {
    const { fixture, frame, isAuthenticated } = await startPlayer();
    let rejectFullscreen!: (error: Error) => void;
    const request = new Promise<void>((_, reject) => (rejectFullscreen = reject));
    Object.defineProperty(frame.parentElement!, 'requestFullscreen', { value: () => request });
    fixture.nativeElement.querySelector('.player-heading button').click();
    isAuthenticated.set(false);
    await fixture.whenStable();
    rejectFullscreen(new Error('Not permitted'));
    await settled();
    await fixture.whenStable();
    expect(document.documentElement.classList.contains('player-maximized')).toBe(false);
    expect(frame.parentElement?.querySelector('.player-toolbar')).toBeNull();
  });
});

describe('player display setting', () => {
  it('can switch a phone between filling the player and the original frame without relaunching', async () => {
    const { frame, fixture, replace } = await startPlayer();
    const page = (fixture.nativeElement as HTMLElement).querySelector('.player-page')!;
    const toggle = page.querySelector<HTMLButtonElement>('.player-ratio')!;
    expect(page.classList.contains('player-fit')).toBe(true);
    expect(toggle.textContent?.trim()).toBe('16:9');
    toggle.click();
    await fixture.whenStable();
    expect(page.classList.contains('player-fit')).toBe(false);
    expect(toggle.textContent?.trim()).toBe('Fill');
    toggle.click();
    await fixture.whenStable();
    expect(page.classList.contains('player-fit')).toBe(true);
    expect(page.querySelector('iframe')).toBe(frame);
    expect(replace).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(frame);
  });

  it("frames the game in its publisher's shape, and widescreen when it is unknown", async () => {
    for (const [mode, expected] of [
      ['portrait', 'portrait'],
      ['fill', 'fill'],
      ['square', 'wide'],
      [undefined, 'wide'],
    ]) {
      TestBed.resetTestingModule();
      const player = setup();
      player.http
        .expectOne(`/api/games/${game.id}${player.query}`)
        .flush({ ...game, displayMode: mode });
      await settled();
      player.http.expectOne(`/api/games/${game.id}/launch${player.query}`).flush(launch);
      await player.fixture.whenStable();
      player.fixture.detectChanges();
      const page = (player.fixture.nativeElement as HTMLElement).querySelector('.player-page')!;
      expect(page.getAttribute('data-display')).toBe(expected);
      expect(!!page.querySelector('.player-ratio')).toBe(expected !== 'fill');
      player.http.verify();
    }
  });
});

describe('player keyboard focus', () => {
  it('gives the game keyboard focus once it starts, so keys reach it and not the page', async () => {
    const { frame } = await startPlayer();
    expect(document.activeElement).toBe(frame);
  });

  it('waits for the frame to become visible before focusing it without scrolling', async () => {
    const player = setup();
    const focus = vi.spyOn(player.frame, 'focus').mockImplementation(() => {
      expect(player.frame.classList.contains('opacity-0')).toBe(false);
    });
    player.http.expectOne(`/api/games/${game.id}${player.query}`).flush(game);
    await settled();
    player.http.expectOne(`/api/games/${game.id}/launch${player.query}`).flush(launch);
    await player.fixture.whenStable();
    Object.defineProperty(player.frame, 'contentDocument', { value: null });
    player.frame.dispatchEvent(new Event('load'));
    await player.fixture.whenStable();
    expect(focus).toHaveBeenCalledWith({ preventScroll: true });
  });

  it('leaves focus where the player put it on the page', async () => {
    const player = setup();
    const link = (player.fixture.nativeElement as HTMLElement).querySelector<HTMLAnchorElement>(
      'a'
    )!;
    link.focus();
    player.http.expectOne(`/api/games/${game.id}${player.query}`).flush(game);
    await settled();
    player.http.expectOne(`/api/games/${game.id}/launch${player.query}`).flush(launch);
    await player.fixture.whenStable();
    Object.defineProperty(player.frame, 'contentDocument', { value: null });
    player.frame.dispatchEvent(new Event('load'));
    await player.fixture.whenStable();
    expect(document.activeElement).toBe(link);
  });

  it('names the frame and the page after the game', async () => {
    const { frame } = await startPlayer();
    expect(frame.title).toBe(game.title);
    expect(document.title).toBe(`${game.title} · Example`);
  });
});

describe('games taken offline', () => {
  it.each([true, false])('blocks loading a game on hold (preview=%s)', async (preview) => {
    const { fixture, http, replace, query } = setup(preview);
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    try {
      http
        .expectOne(`/api/games/${game.id}${query}`)
        .flush({ title: 'Not found' }, { status: 404, statusText: 'Not Found' });
      await fixture.whenStable();
      fixture.detectChanges();
      expect(replace).not.toHaveBeenCalled();
      expect(fixture.nativeElement.textContent).toContain('This title is unavailable');
    } finally {
      log.mockRestore();
    }
  });

  it('does not open the frame if a game goes offline between details and launch', async () => {
    const { fixture, http, replace } = setup(false);
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    try {
      http.expectOne(`/api/games/${game.id}`).flush(game);
      await settled();
      http
        .expectOne(`/api/games/${game.id}/launch`)
        .flush({ title: 'Not found' }, { status: 404, statusText: 'Not Found' });
      await fixture.whenStable();
      fixture.detectChanges();
      expect(replace).not.toHaveBeenCalled();
      expect(fixture.nativeElement.textContent).toContain('This title is unavailable');
    } finally {
      log.mockRestore();
    }
  });
});

describe('player frame navigation', () => {
  it.each([
    ['play', false, 1],
    ['listen', false, 0],
    ['play', true, 0],
  ] as const)(
    'counts a redeemed %s launch once, except in preview=%s',
    async (action, preview, count) => {
      const slot = 'c395cf47-498f-48db-b5ff-e55087c06946';
      const revision = 'b89de517-f961-440d-bab9-3797bc152a6e';
      const { fixture, frame, http, query } = setup(preview, undefined, undefined, {
        slot,
        revision,
        route: 'ignored',
      });
      const record = vi.spyOn(TestBed.inject(BrowserActions), 'count');
      http
        .expectOne('/api/games/test-game' + query)
        .flush({ ...game, artifact: { action, categories: [] } });
      await settled();
      const expected = preview ? query : '?slot=' + slot + '&revision=' + revision;
      http.expectOne('/api/games/test-game/launch' + expected).flush(launch);
      await fixture.whenStable();

      const emit = (
        origin = launch.contentOrigin,
        nonce = launch.bridgeNonce,
        source = frame.contentWindow
      ) => {
        window.dispatchEvent(
          new MessageEvent('message', {
            source,
            origin,
            data: { type: 'ayrport.redeemed.v1', nonce },
          })
        );
      };
      Object.defineProperty(frame, 'contentDocument', { value: null });
      frame.dispatchEvent(new Event('load'));
      emit('https://other.invalid');
      emit(launch.contentOrigin, 'wrong');
      emit(launch.contentOrigin, launch.bridgeNonce, window);
      expect(record).not.toHaveBeenCalledWith('game_started');
      emit();
      emit();
      expect(record.mock.calls.filter(([name]) => name === 'game_started')).toHaveLength(count);
      fixture.destroy();
    }
  );

  it.each([true, false])(
    'replaces the blank frame when launching a game (preview=%s)',
    async (preview) => {
      const { fixture, http, frame, replace, query } = setup(preview);
      // An explicit blank src followed by a game src can consume the first browser Back.
      expect(frame.hasAttribute('src')).toBe(false);
      expect(replace).not.toHaveBeenCalled();
      http.expectOne(`/api/games/${game.id}${query}`).flush(game);
      await settled();
      http.expectOne(`/api/games/${game.id}/launch${query}`).flush(launch);
      await fixture.whenStable();

      expect(replace).toHaveBeenCalledExactlyOnceWith(
        prepareEmbedUrl(launch, document.location.origin).href
      );
      expect(frame.hasAttribute('src')).toBe(false);
      expect(frame.classList.contains('opacity-0')).toBe(true);
      expect(
        fixture.nativeElement.querySelector('.game-player [role="status"]').textContent
      ).toContain('Opening…');

      // A delayed load of the original blank document must not uncover a white frame.
      frame.dispatchEvent(new Event('load'));
      await fixture.whenStable();
      expect(frame.classList.contains('opacity-0')).toBe(true);

      // Once the isolated launch document loads, the app can reveal its dark loading screen.
      Object.defineProperty(frame, 'contentDocument', { value: null });
      frame.dispatchEvent(new Event('load'));
      await fixture.whenStable();
      expect(frame.classList.contains('opacity-0')).toBe(false);
      expect(fixture.nativeElement.querySelector('.game-player [role="status"]')).toBeNull();
      expect(frame.parentElement?.getAttribute('aria-busy')).toBe('false');
    }
  );

  it('replaces the game with a blank frame and disposes its bridge on sign-out', async () => {
    const { fixture, http, frame, replace, postMessage, isAuthenticated, query } = setup();
    http.expectOne(`/api/games/${game.id}${query}`).flush(game);
    await settled();
    http.expectOne(`/api/games/${game.id}/launch${query}`).flush(launch);
    await fixture.whenStable();
    isAuthenticated.set(false);
    await fixture.whenStable();

    expect(replace).toHaveBeenLastCalledWith('about:blank');
    expect(postMessage).toHaveBeenCalledWith(
      expect.objectContaining({ type: 'invalidate' }),
      launch.contentOrigin
    );
    expect(frame.classList.contains('opacity-0')).toBe(true);
    expect(frame.parentElement?.classList.contains('hidden')).toBe(true);
    Object.defineProperty(frame, 'contentDocument', { value: null });
    frame.dispatchEvent(new Event('load'));
    await fixture.whenStable();
    expect(frame.classList.contains('opacity-0')).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Your sign-in session ended.');
  });

  it('does not navigate a frame after leaving the player during launch', async () => {
    const { fixture, http, replace, query } = setup();
    http.expectOne(`/api/games/${game.id}${query}`).flush(game);
    await settled();
    const pendingLaunch = http.expectOne(`/api/games/${game.id}/launch${query}`);
    fixture.destroy();
    pendingLaunch.flush(launch);
    await settled();

    expect(replace).not.toHaveBeenCalled();
  });
});

describe('player loading progress', () => {
  const origin = 'https://g-l0123456789abcdef0123456789abcdef.game.example.net';
  const timedLaunch: LaunchResponse = {
    ...launch,
    embedUrl: `${origin}/__launch#ticket=opaque-ticket`,
    contentOrigin: origin,
  };
  const reportUrl = `/api/games/${game.id}/launches/01234567-89ab-cdef-0123-456789abcdef/report`;
  const illustration = testImage('art', { kind: 'illustration' });
  const illustrated = {
    ...game,
    media: { logo: null, gallery: [testImage('screenshot'), illustration] },
  };

  async function launchTimed(preview: boolean, card: GameCard = game) {
    const player = setup(preview);
    player.http.expectOne(`/api/games/${game.id}${player.query}`).flush(card);
    await settled();
    player.http.expectOne(`/api/games/${game.id}/launch${player.query}`).flush(timedLaunch);
    await player.fixture.whenStable();
    const element = player.fixture.nativeElement as HTMLElement;
    return {
      ...player,
      bar: () => element.querySelector('[data-testid="game-progress"]'),
      starting: () => element.querySelector('[data-testid="game-starting"]'),
      art: () => element.querySelector<HTMLImageElement>('[data-testid="game-illustration"]'),
      showGame: () => element.querySelector<HTMLButtonElement>('[data-testid="show-game"]'),
      async signal(data: Record<string, unknown>) {
        window.dispatchEvent(
          new MessageEvent('message', {
            source: player.frame.contentWindow as Window,
            origin,
            data: {
              protocol: 'ayrport.bridge',
              version: 2,
              type: 'lifecycle',
              nonce: timedLaunch.bridgeNonce,
              ...data,
            },
          })
        );
        await player.fixture.whenStable();
        player.fixture.detectChanges();
      },
      async loadFrame() {
        Object.defineProperty(player.frame, 'contentDocument', { value: null });
        player.frame.dispatchEvent(new Event('load'));
        await player.fixture.whenStable();
      },
    };
  }

  it('shows the progress the game reports and reports its load time once it is ready', async () => {
    let now = 1_000;
    const clock = vi.spyOn(performance, 'now').mockImplementation(() => now);
    try {
      const player = await launchTimed(false);
      expect(player.bar()).toBeNull();

      // Before its document has loaded: under "Opening…".
      await player.signal({ event: 'loading', progress: 0.25 });
      expect(player.bar()?.getAttribute('aria-valuenow')).toBe('25');
      expect(player.bar()?.closest('[role="status"]')).not.toBeNull();

      // Once the game shows: a thin bar over its top edge.
      await player.loadFrame();
      await player.signal({ event: 'loading', progress: 0.6 });
      expect(player.bar()?.getAttribute('aria-valuenow')).toBe('60');
      expect(player.bar()?.closest('[role="status"]')).toBeNull();
      // Another frame's signal changes nothing.
      window.dispatchEvent(
        new MessageEvent('message', {
          source: window,
          origin,
          data: { protocol: 'ayrport.bridge', version: 2, type: 'lifecycle', event: 'ready' },
        })
      );
      await player.fixture.whenStable();
      expect(player.bar()).not.toBeNull();

      now = 3_456.4;
      await player.signal({ event: 'ready' });
      expect(player.bar()).toBeNull();
      const report = player.http.expectOne(reportUrl);
      expect(report.request.method).toBe('POST');
      expect(report.request.body).toEqual({
        source: 'here',
        device: 'computer',
        loadMilliseconds: 2_456,
        seconds: 2,
      });
      report.flush(null, { status: 204, statusText: 'No Content' });

      // Only the first ready() counts, and progress after it is ignored.
      await player.signal({ event: 'ready' });
      await player.signal({ event: 'loading', progress: 0.9 });
      expect(player.bar()).toBeNull();
      player.http.expectNone(reportUrl);
    } finally {
      clock.mockRestore();
    }
  });

  it('preloads the illustration and shows it only between download completion and ready', async () => {
    const player = await launchTimed(true, illustrated);
    await player.loadFrame();
    expect(player.art()).toBeNull();
    await player.signal({ event: 'loading', progress: 0.25 });
    const image = player.art()!;
    expect(image.getAttribute('src')).toBe(illustration.renditions.preview!.url);
    expect(image.getAttribute('alt')).toBe('');
    image.dispatchEvent(new Event('load'));
    // The bar rounds up, but the engine still owns the screen until it reports exactly 1.
    await player.signal({ event: 'loading', progress: 0.999 });
    expect(player.bar()).not.toBeNull();
    expect(player.starting()).toBeNull();
    expect(image.closest('[hidden]')).not.toBeNull();
    expect(player.frame.classList.contains('pointer-events-none')).toBe(false);
    await player.signal({ event: 'loading', progress: 1 });
    expect(player.bar()).toBeNull();
    expect(player.art()).toBe(image);
    expect(image.closest('[hidden]')).toBeNull();
    expect(player.starting()?.getAttribute('role')).toBe('status');
    expect(player.starting()?.textContent).toContain(game.title);
    expect(player.starting()?.textContent).toContain('Opening');
    expect(player.starting()?.querySelector('.player-spinner[aria-hidden="true"]')).not.toBeNull();
    expect(player.starting()?.classList.contains('pointer-events-none')).toBe(true);
    expect(player.frame.classList.contains('opacity-0')).toBe(false);
    expect(player.frame.hasAttribute('inert')).toBe(false);
    expect(player.frame.classList.contains('pointer-events-none')).toBe(true);
    expect(player.frame.getAttribute('tabindex')).toBe('-1');
    const focus = vi.spyOn(player.frame, 'focus');
    await player.signal({ event: 'ready' });
    expect(player.starting()).toBeNull();
    expect(player.art()).toBeNull();
    expect(focus).not.toHaveBeenCalled();
    expect(player.frame.hasAttribute('tabindex')).toBe(false);
    expect(player.frame.classList.contains('pointer-events-none')).toBe(false);
    expect(player.fixture.nativeElement.querySelector('iframe')).toBe(player.frame);
    expect(player.replace).toHaveBeenCalledOnce();
    player.http.expectNone((r) => r.url.endsWith('/ready'));
  });

  it('leaves other page controls focused when the illustration disappears', async () => {
    const player = await launchTimed(true, illustrated);
    await player.loadFrame();
    await player.signal({ event: 'loading', progress: 1 });
    player.art()!.dispatchEvent(new Event('load'));
    await player.fixture.whenStable();
    const link = (player.fixture.nativeElement as HTMLElement).querySelector('a')!;
    link.focus();
    await player.signal({ event: 'ready' });
    expect(document.activeElement).toBe(link);
  });

  it.each([
    { label: 'no media', media: undefined },
    {
      label: 'only a logo and a screenshot',
      media: { logo: testImage('icon', { kind: 'logo' }), gallery: [testImage('screen')] },
    },
  ])('keeps the game visible with $label', async ({ media }) => {
    const player = await launchTimed(true, { ...game, media });
    await player.loadFrame();
    await player.signal({ event: 'loading', progress: 1 });
    expect(player.art()).toBeNull();
    expect(player.starting()?.textContent).toContain('Opening');
    expect(player.starting()?.querySelector('.player-spinner')).not.toBeNull();
    expect(player.frame.classList.contains('pointer-events-none')).toBe(false);
    await player.signal({ event: 'ready' });
    expect(player.starting()).toBeNull();
  });

  it('never covers the game with a pending or broken image', async () => {
    const player = await launchTimed(true, illustrated);
    await player.loadFrame();
    await player.signal({ event: 'loading', progress: 1 });
    const image = player.art()!;
    expect(image.closest('[hidden]')).not.toBeNull();
    expect(player.frame.classList.contains('pointer-events-none')).toBe(false);
    image.dispatchEvent(new Event('error'));
    await player.fixture.whenStable();
    expect(player.art()).toBeNull();
    expect(player.starting()?.textContent).toContain('Opening');
    expect(player.frame.classList.contains('opacity-0')).toBe(false);
    await player.signal({ event: 'ready' });
    expect(player.starting()).toBeNull();
  });

  it('uses the authenticated media request and releases the private image on ready', async () => {
    const urls = stubObjectUrls();
    const { full } = illustration.renditions;
    const privateArt = { ...illustration, public: false, renditions: { full } };
    const player = await launchTimed(true, {
      ...game,
      media: { logo: null, gallery: [privateArt] },
    });
    await player.loadFrame();
    await player.signal({ event: 'loading', progress: 1 });
    const request = player.http.expectOne(full.url);
    expect(request.request.responseType).toBe('blob');
    expect(request.request.context.get(SKIP_ERROR_TOAST)).toBe(true);
    expect(player.art()?.hasAttribute('src')).toBe(false);
    request.flush(new Blob(['webp'], { type: 'image/webp' }));
    expect(player.art()?.getAttribute('src')).toBe('blob:media-1');
    await player.signal({ event: 'ready' });
    expect(urls.revoked).toEqual(['blob:media-1']);
    expect(player.art()).toBeNull();
  });

  it('drops a pending artwork request if the game is ready before the image', async () => {
    const player = await launchTimed(true, {
      ...game,
      media: { logo: null, gallery: [{ ...illustration, public: false }] },
    });
    await player.loadFrame();
    await player.signal({ event: 'loading', progress: 1 });
    const request = player.http.expectOne(illustration.renditions.preview!.url);
    await player.signal({ event: 'ready' });
    expect(request.cancelled).toBe(true);
    expect(player.art()).toBeNull();
    expect(player.starting()).toBeNull();
    expect(player.frame.classList.contains('pointer-events-none')).toBe(false);
  });

  it('lets players reveal a slow game without restarting it or fabricating readiness', async () => {
    const player = await launchTimed(false, illustrated);
    await player.loadFrame();
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    await player.signal({ event: 'loading', progress: 1 });
    player.art()!.dispatchEvent(new Event('load'));
    player.fixture.detectChanges();
    expect(player.showGame()).toBeNull();
    await vi.advanceTimersByTimeAsync(5_000);
    player.fixture.detectChanges();
    player.showGame()!.click();
    player.fixture.detectChanges();
    expect(player.art()).toBeNull();
    expect(player.showGame()).toBeNull();
    expect(player.frame.classList.contains('pointer-events-none')).toBe(false);
    expect(document.activeElement).toBe(player.frame);
    expect(player.fixture.nativeElement.querySelector('iframe')).toBe(player.frame);
    expect(player.replace).toHaveBeenCalledOnce();
    player.http.expectNone(reportUrl);
    await player.signal({ event: 'ready' });
    player.http.expectOne(reportUrl).flush(null, { status: 204, statusText: 'No Content' });
  });

  it('clears stale reports without fabricating readiness and still records a late ready', async () => {
    const player = await launchTimed(false, illustrated);
    await player.loadFrame();
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    await player.signal({ event: 'loading', progress: 0.9 });
    player.art()!.dispatchEvent(new Event('load'));
    await vi.advanceTimersByTimeAsync(20_000);
    await player.signal({ event: 'loading', progress: 1 });
    await vi.advanceTimersByTimeAsync(20_000);
    expect(player.starting()).not.toBeNull();
    await vi.advanceTimersByTimeAsync(10_000);
    player.fixture.detectChanges();
    expect(player.starting()).toBeNull();
    expect(player.art()).toBeNull();
    expect(player.showGame()).toBeNull();
    expect(player.frame.classList.contains('pointer-events-none')).toBe(false);
    player.http.expectNone(reportUrl);
    await player.signal({ event: 'ready' });
    player.http.expectOne(reportUrl).flush(null, { status: 204, statusText: 'No Content' });
  });

  it('keeps playing when the report cannot be recorded', async () => {
    const player = await launchTimed(false);
    await player.loadFrame();
    await player.signal({ event: 'ready' });
    player.http
      .expectOne(reportUrl)
      .flush(null, { status: 503, statusText: 'Service Unavailable' });
    await player.fixture.whenStable();
    expect(player.frame.classList.contains('opacity-0')).toBe(false);
    expect((player.fixture.nativeElement as HTMLElement).textContent).not.toContain(
      'could not start'
    );
  });
});

describe('room invitations', () => {
  const room = '0f8fad5b-d9cb-469f-a165-70867728950e';
  const other = '7c9e6679-7425-40de-944b-e07fc1f90ae7';

  /** Asks as the game does, and returns what it is answered. */
  async function ask(
    player: Awaited<ReturnType<typeof startPlayer>>,
    method: string,
    payload = {}
  ) {
    window.dispatchEvent(
      new MessageEvent('message', {
        source: player.frame.contentWindow as Window,
        origin: launch.contentOrigin,
        data: {
          protocol: 'ayrport.bridge',
          version: 2,
          type: 'request',
          nonce: launch.bridgeNonce,
          id: method,
          method,
          payload,
        },
      })
    );
    await player.fixture.whenStable();
    return player.postMessage.mock.lastCall?.[0];
  }

  it('tells the game which room its player was invited to, and only when the link names one', async () => {
    const invited = await startPlayer(false, room);
    expect(await ask(invited, 'getInvitation')).toMatchObject({
      ok: true,
      result: { roomId: room },
    });
  });

  it.each([undefined, 'lobby', `${room}&x`])(
    'has no invitation with the room %s',
    async (value) => {
      const player = await startPlayer(false, value);
      expect(await ask(player, 'getInvitation')).toMatchObject({ ok: true, result: null });
    }
  );

  it("opens one dialog with the link into the game's room, and returns to the game", async () => {
    const player = await startPlayer();
    const page = player.fixture.nativeElement as HTMLElement;
    const dialog = () => page.querySelector('[data-testid="room-invitation"]');
    expect(await ask(player, 'inviteToRoom', { roomId: 'lobby' })).toMatchObject({
      error: { code: 'invalid-request' },
    });
    expect(dialog()).toBeNull();

    expect(await ask(player, 'inviteToRoom', { roomId: room })).toMatchObject({
      ok: true,
      result: { opened: true },
    });
    const share = vi.spyOn(TestBed.inject(LinkSharing), 'share').mockResolvedValue('copied');
    dialog()!.querySelector<HTMLButtonElement>('[data-testid="share"]')!.click();
    expect(share).toHaveBeenCalledWith({
      title: game.title,
      text: 'Play Test game with me:',
      url: `/artifacts/test-game/open?preview=true&room=${room}`,
    });
    // The game can't put another one on top.
    expect(await ask(player, 'inviteToRoom', { roomId: other })).toMatchObject({
      ok: false,
      error: { code: 'busy' },
    });

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await player.fixture.whenStable();
    expect(dialog()).toBeNull();
    expect(document.activeElement).toBe(player.frame);
  });

  it('asks a guest to sign in before the game starts, or to play without joining', async () => {
    const player = setup(false, undefined, room);
    player.isAuthenticated.set(false);
    player.http.expectOne(`/api/games/${game.id}`).flush(game);
    await settled();
    player.fixture.detectChanges();
    const page = player.fixture.nativeElement as HTMLElement;
    const buttons = [
      ...page.querySelectorAll<HTMLButtonElement>('[data-testid="room-sign-in"] button'),
    ];
    buttons[0].click();
    expect(player.login).toHaveBeenCalledWith();

    buttons[1].click();
    player.http.expectOne(`/api/games/${game.id}`).flush(game);
    await settled();
    player.http.expectOne(`/api/games/${game.id}/launch`).flush({ ...launch, canSave: false });
    await player.fixture.whenStable();
    expect(page.querySelector('[data-testid="room-sign-in"]')).toBeNull();
    expect(player.replace).toHaveBeenCalledTimes(1);
  });
});

describe('player save indicators', () => {
  const url = '/api/games/test-game/saves/autosave?preview=true';
  const checkpoint = {
    slot: 'autosave',
    expectedRevision: null,
    requestKey: 'one',
    data: { level: 5 },
  };
  const receipt = { slot: 'autosave', updatedAt: '2026-01-01T02:30:00Z', revision: '"r-1"' };
  async function play(guest = false) {
    const player = await startPlayer(guest);
    const page = player.fixture.nativeElement as HTMLElement;
    return {
      ...player,
      page,
      send(method: string, payload: unknown) {
        window.dispatchEvent(
          new MessageEvent('message', {
            source: player.frame.contentWindow as Window,
            origin: launch.contentOrigin,
            data: {
              protocol: 'ayrport.bridge',
              version: 2,
              type: 'request',
              nonce: launch.bridgeNonce,
              id: method,
              method,
              payload,
            },
          })
        );
        player.fixture.detectChanges();
      },
      status() {
        player.fixture.detectChanges();
        return page.querySelector('[data-testid="save-status"]')?.textContent;
      },
    };
  }
  it('shows a confirmed time in both player modes and guards closing the tab while the write is unconfirmed', async () => {
    const player = await play();
    expect(player.status()).toContain('Nothing saved yet');
    player.send('loadSave', { slot: 'autosave' });
    player.http
      .expectOne(url)
      .flush({ code: 'save-not-found' }, { status: 404, statusText: 'Missing' });
    await player.fixture.whenStable();
    await vi.waitFor(() => expect(player.status()).toContain('Progress saves to your account'));
    player.send('save', checkpoint);
    const request = player.http.expectOne(url);
    expect(player.status()).toContain('Saving…');
    const event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    // Within the app it may be left: the save goes on behind the next page.
    expect(player.fixture.componentInstance.canLeave()).toBe(true);
    request.flush(receipt);
    await vi.waitFor(() => expect(player.status()).toContain('Saved to your account'));
    expect(player.page.querySelector('time')?.dateTime).toEqual(receipt.updatedAt);
    player.page.querySelector<HTMLButtonElement>('button[aria-label="Fullscreen"]')!.click();
    await player.fixture.whenStable();
    expect(
      player.page.querySelector('.player-toolbar [data-testid="save-status"]')?.textContent
    ).toContain('Saved to your account');
    const next = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(next);
    expect(next.defaultPrevented).toBe(false);
  });

  it('keeps a conflict visible through reloads and unrelated saves, then clears the warning after success', async () => {
    const player = await play();
    player.send('save', checkpoint);
    player.http
      .expectOne(url)
      .flush({ code: 'save-conflict' }, { status: 412, statusText: 'Conflict' });
    await player.fixture.whenStable();
    await vi.waitFor(() => expect(player.status()).toContain('Save conflict'));
    player.send('loadSave', { slot: 'autosave' });
    player.http.expectOne(url).flush({ ...receipt, data: { level: 6 } });
    player.send('save', { ...checkpoint, slot: 'record' });
    player.http.expectOne(url.replace('autosave', 'record')).flush({ ...receipt, slot: 'record' });
    await player.fixture.whenStable();
    await vi.waitFor(() => expect(player.status()).toContain('Save conflict'));
    const guard = player.fixture.componentInstance.canLeave();
    const decide = vi.fn();
    if (guard !== true) guard.subscribe(decide);
    await vi.waitFor(() => {
      player.fixture.detectChanges();
      expect(player.page.querySelector('[role="alertdialog"]')).not.toBeNull();
    });
    player.page.querySelector<HTMLButtonElement>('[role="alertdialog"] [autofocus]')!.click();
    expect(decide).toHaveBeenCalledWith(false);
    player.send('save', { ...checkpoint, expectedRevision: receipt.revision, requestKey: 'two' });
    player.http.expectOne(url).flush({ ...receipt, revision: '"r-2"' });
    await player.fixture.whenStable();
    await vi.waitFor(() => expect(player.status()).toContain('Saved to your account'));
    player.send('deleteSave', { slot: 'autosave', expectedRevision: '"r-2"' });
    const deletion = player.http.expectOne(url);
    expect(deletion.request.method).toBe('DELETE');
    expect(player.status()).not.toContain('Saved to your account');
    deletion.flush(null);
    await player.fixture.whenStable();
    await vi.waitFor(() => expect(player.status()).toContain('Progress saves to your account'));
  });

  it('guards a failed automatic load while still allowing a successful read retry', async () => {
    const player = await play();
    const warned = () => {
      const event = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(event);
      return event.defaultPrevented;
    };
    player.send('loadSave', { slot: 'autosave' });
    expect(warned()).toBe(true);
    player.http.expectOne(url).error(new ProgressEvent('network'));
    await vi.waitFor(() => expect(player.status()).toContain('Load failed'));
    expect(warned()).toBe(true);
    player.send('loadSave', { slot: 'autosave' });
    expect(warned()).toBe(true);
    player.http.expectOne(url).flush({ ...receipt, data: { level: 6 } });
    await vi.waitFor(() => expect(player.status()).toContain('Save found'));
    expect(warned()).toBe(false);
    player.send('save', { ...checkpoint, slot: 'main' });
    expect(warned()).toBe(true);
    player.http.expectOne(url.replace('autosave', 'main')).flush({ ...receipt, slot: 'main' });
    await vi.waitFor(() => expect(warned()).toBe(false));
    expect(player.status()).toContain('Save found');
  });

  it('shows a guest save only after the device commit, and starts fresh without it when asked', async () => {
    vi.stubGlobal('indexedDB', new IDBFactory());
    vi.stubGlobal('IDBKeyRange', IDBKeyRange);
    const player = await play(true);
    player.send('loadSave', { slot: 'autosave' });
    await vi.waitFor(() => expect(player.status()).toContain('Progress stays on this device'));
    player.send('save', checkpoint);
    expect(player.status()).toContain('Saving…');
    await vi.waitFor(() => expect(player.status()).toContain('Saved on this device'));
    [...player.page.querySelectorAll('button')]
      .find((button) => button.textContent.trim() === 'Start fresh')!
      .click();
    player.fixture.detectChanges();
    player.page.querySelector<HTMLButtonElement>('[data-testid="confirm"]')!.click();
    expect(player.replace).toHaveBeenLastCalledWith('about:blank');
    const again = await vi.waitFor(() => player.http.expectOne(`/api/games/${game.id}`));
    expect(
      await AutosaveStore.forGuest(game.id)!.guestRequest('loadSave', { slot: 'autosave' })
    ).toBeNull();
    again.flush(game);
    (await vi.waitFor(() => player.http.expectOne(`/api/games/${game.id}/launch`))).flush({
      ...launch,
      canSave: false,
    });
    await player.fixture.whenStable();
    expect(player.replace).toHaveBeenLastCalledWith(expect.stringContaining(launch.embedUrl));
    player.frame.dispatchEvent(new Event('load'));
    expect(player.status()).toContain('Nothing saved yet');
  });

  it('stops the old game on an account switch and ignores a late receipt', async () => {
    const player = await play();
    player.send('save', checkpoint);
    const pending = player.http.expectOne(url);
    player.userId.set('new-account');
    await player.fixture.whenStable();
    expect(player.replace).toHaveBeenLastCalledWith('about:blank');
    pending.flush(receipt);
    await player.fixture.whenStable();
    expect(player.status()).toBeUndefined();
    expect(player.postMessage).not.toHaveBeenCalledWith(
      expect.objectContaining({ ok: true }),
      expect.anything()
    );
  });
});
