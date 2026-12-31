import { BrowserActions } from '@jagveerllc/platform/measurement';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { AuthService } from '@jagveerllc/platform/auth';
import { LinkSharing } from '@jagveerllc/platform/ui';
import { provideTestInstance } from '@/core/instance.testing';
import { DeviceProgressStore } from '@/core/work/device-progress';
import { RIGHTS, type Launch, SANDBOX } from '@/core/work/launch';
import { ROOMS } from '@/core/work/rooms';
import { TestWork, testLaunch } from '@/core/work/work.testing';
import type { WorkFile, WorkView } from './work-view';
import { testImage } from './media.testing';
import { PlayPage } from './player.page';

const file: WorkFile = {
  id: testLaunch.contents.id,
  version: '1.0.0',
  language: 'en',
  creators: [],
  accessibility: { features: [], hazards: [], modes: [], control: [], sufficient: [] },
} as unknown as WorkFile;
const work: WorkView = {
  id: 'w-1',
  slug: 'test-game',
  title: 'Test game',
  description: 'A preview',
  action: 'play',
  maker: { handle: 'ada' } as WorkView['maker'],
  file,
};
const page = '/api/makers/ada/works/test-game';
const launches = '/api/works/w-1/launch';
const report = `/api/works/w-1/launches/${testLaunch.launchId}/report`;
const services = '/api/works/w-1/services?release=release-1';
const fullscreenProperties = new Map(
  ['fullscreenElement', 'exitFullscreen'].map((key) => [
    key,
    Object.getOwnPropertyDescriptor(document, key),
  ])
);

/** The page of a title, or with `id` the one that a maker tests on. */
function setup({
  guest = false,
  query = {},
  id,
}: { guest?: boolean; query?: Record<string, string>; id?: string } = {}) {
  vi.stubGlobal('indexedDB', new IDBFactory());
  vi.stubGlobal('IDBKeyRange', IDBKeyRange);
  const isAuthenticated = signal(!guest);
  const userId = signal<string | null>(guest ? null : 'member');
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
            paramMap: convertToParamMap(id ? { workId: id } : { handle: 'ada', slug: 'test-game' }),
            queryParamMap: convertToParamMap(query),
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
  const el = fixture.nativeElement as HTMLElement;
  const frame = el.querySelector('iframe')!;
  const http = TestBed.inject(HttpTestingController);
  const player = {
    fixture,
    el,
    frame,
    http,
    isAuthenticated,
    userId,
    login,
    work: new TestWork(frame),
    find: <T extends HTMLElement = HTMLElement>(name: string) =>
      el.querySelector<T>(`[data-testid="${name}"]`),
    button: (label: string) =>
      [...el.querySelectorAll('button')].find(
        (button) => (button.ariaLabel ?? button.textContent.trim()) === label
      )!,
    next: (url: string) => vi.waitFor(() => http.expectOne(url)),
    settle: async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    },
    /** Answers what the page asks for before the work starts. */
    async launch(given: WorkView = work, launch: Launch = testLaunch): Promise<void> {
      (await player.next(id ? `/api/works/${id}?preview=true` : page)).flush(given);
      (await player.next(launches)).flush({ ...launch, canSave: !guest });
    },
    /** The same, until the person can begin. */
    async play(given: WorkView = work, launch: Launch = testLaunch): Promise<void> {
      await player.launch(given, launch);
      await player.work.start(launch);
      await player.work.say('ready');
      await player.settle();
      http.match(report);
    },
  };
  return player;
}

/** Whether closing the tab now asks the person first. */
function warns(): boolean {
  const event = new Event('beforeunload', { cancelable: true });
  window.dispatchEvent(event);
  return event.defaultPrevented;
}

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  for (const [key, descriptor] of fullscreenProperties) {
    if (descriptor) Object.defineProperty(document, key, descriptor);
    else Reflect.deleteProperty(document, key);
  }
  const http = TestBed.inject(HttpTestingController);
  TestBed.resetTestingModule();
  // A play that is left reports how long it was.
  http.match(report);
  http.verify();
});

describe('the frame of a work', () => {
  it('has the rights that the format gives it, and no more', async () => {
    const { frame, launch, work } = setup();
    expect(frame.getAttribute('sandbox')).toBe(SANDBOX);
    expect(frame.getAttribute('allow')).toBe(RIGHTS);
    expect(frame.getAttribute('referrerpolicy')).toBe('no-referrer');
    // An explicit blank src followed by the work's would take the first Back of the browser.
    expect(frame.hasAttribute('src')).toBe(false);
    await launch();
    await work.start();
    expect(frame.hasAttribute('src')).toBe(false);
  });

  it('is named after the work, and so is the page', async () => {
    const { frame, play, el } = setup();
    await play({ ...work, language: 'de' });
    expect(frame.title).toBe('Test game');
    expect(frame.lang).toBe('de');
    expect(el.querySelector('h1')!.lang).toBe('de');
    expect(document.title).toBe('Test game · Example');
  });

  it('gets the greeting of the format', async () => {
    document.documentElement.lang = 'en';
    const { play, work } = setup({ query: { chapter: 'two' } });
    const chapter = { ...testLaunch, chapter: 'two' };
    await play(undefined, chapter);
    expect(work.welcome).toMatchObject({
      version: 1,
      language: 'en',
      preview: null,
      chapter: 'two',
      paused: false,
      services: ['saves', 'settings', 'scores', 'achievements', 'person'],
    });
  });

  it('isn’t led anywhere after the person left', async () => {
    const { fixture, next, work } = setup();
    (await next(page)).flush({ ...work, id: 'w-1' });
    const request = await next(launches);
    fixture.destroy();
    request.flush(testLaunch);
    await new Promise((done) => setTimeout(done));
    expect(work.addresses).toEqual([]);
  });

  it('asks for another way in when the first one was too old', async () => {
    const player = setup();
    await player.launch();
    await vi.waitFor(() => expect(player.work.addresses).toHaveLength(1));
    await player.work.cleaned();
    player.work.post({ ayrport: 'refused', code: 'expired' });
    player.work.loaded();
    (await player.next(launches)).flush(testLaunch);
    await player.work.start();
    expect(player.find('title-unavailable')).toBeNull();
  });
});

describe('what a person has to know before a work starts', () => {
  it('is that it has mature themes', async () => {
    const { el, next, button, settle, work: frame } = setup();
    const notice = {
      ...work,
      requiresAcknowledgement: true,
      content: { audience: 'mature', notes: ['Bereavement'] } as WorkView['content'],
    };
    (await next(page)).flush(notice);
    await settle();
    expect(el.querySelector('h1')!.textContent).toContain('Test game');
    expect(el.querySelector('[data-asks="mature"] + ul')!.textContent).toContain('Bereavement');
    button('Show this artifact').click();
    const yes = await next('/api/works/w-1/acknowledge');
    expect(yes.request.body).toEqual({ notes: ['Bereavement'] });
    yes.flush(null);
    (await next(page)).flush(work);
    (await next(launches)).flush(testLaunch);
    await frame.start();
    await settle();
    expect(el.textContent).not.toContain('Bereavement');
  });

  it('is that it flashes, once until the page loads anew', async () => {
    const { el, next, button, settle, http } = setup();
    const flashing = {
      ...work,
      file: { ...file, accessibility: { ...file.accessibility, hazards: ['flashing'] } },
    } as WorkView;
    (await next(page)).flush(flashing);
    await settle();
    expect(el.querySelector('[data-asks="flashing"]')).not.toBeNull();
    http.expectNone(launches);
    button('Show this artifact').click();
    (await next(page)).flush(flashing);
    (await next(launches)).flush(testLaunch);
  });

  it('is what it needs and doesn’t get here, and then it never starts', async () => {
    const { next, find, settle, http } = setup();
    (await next(page)).flush({ ...work, file: { ...file, requires: ['example.com:pets'] } });
    await settle();
    expect(find('start-missing')!.textContent).toContain('example.com:pets');
    expect(find('start-missing')!.querySelector('button')).toBeNull();
    http.expectNone(launches);
  });

  it('is whether it may have their name', async () => {
    const { next, find, button, settle, work: frame } = setup();
    (await next(page)).flush({ ...work, showsName: null, file: { ...file, uses: ['person'] } });
    await settle();
    expect(find('start-name')).not.toBeNull();
    button('Play without it').click();
    const answer = await next('/api/works/w-1/name');
    expect(answer.request.body).toEqual({ shown: false });
    answer.flush(null);
    (await next(launches)).flush(testLaunch);
    await frame.start();
  });

  it('is its price: the page of the title has that', async () => {
    const { next, http } = setup({ query: { chapter: 'two' } });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    (await next(page)).flush({
      ...work,
      purchase: { url: 'https://account.example.com/marketplace', offers: [] },
    });
    await vi.waitFor(() =>
      expect(navigate).toHaveBeenCalledWith(['/u/ada/test-game'], {
        replaceUrl: true,
        queryParams: { chapter: 'two' },
      })
    );
    http.expectNone(launches);
  });
});

describe('a maker’s own test', () => {
  it('starts the version that the address names, and says that players don’t have it', async () => {
    const {
      next,
      find,
      el,
      settle,
      http,
      work: frame,
    } = setup({
      id: 'w-1',
      query: { preview: 'true', release: 'release-2' },
    });
    (await next('/api/works/w-1?preview=true')).flush(work);
    const request = await next(launches);
    expect(request.request.body).toEqual({ test: true, release: 'release-2' });
    request.flush(testLaunch);
    await frame.start();
    await frame.say('ready');
    await settle();
    expect(find('preview-release')!.textContent).toContain('They play the live one');
    const details = el.querySelector('.player-actions a')!.getAttribute('href');
    expect(details).toBe('/artifacts/w-1?preview=true&release=release-2');
    expect(el.querySelector('[aria-label="Comments"]')).toBeNull();
    // Nobody counts it.
    http.expectNone(report);
    const answer = frame.ask('achievements.list');
    const asked = await next(`${services}&test=true`);
    asked.flush({ result: { achievements: [] } });
    expect(await answer).toEqual({ achievements: [{ id: 'first', unlockedAt: null }] });
  });

  it('is nothing that somebody gets by naming a version', async () => {
    const { next } = setup({ query: { release: 'release-2' } });
    (await next(page)).flush(work);
    expect((await next(launches)).request.body).toEqual({});
  });
});

describe('a title that can’t be played', () => {
  it.each(['its page', 'its start'])('says so when %s isn’t there', async (what) => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { next, el, settle, work: frame } = setup();
    const gone = { status: 404, statusText: 'Not Found' };
    if (what === 'its start') {
      (await next(page)).flush(work);
      (await next(launches)).flush({ title: 'Not found' }, gone);
    } else (await next(page)).flush({ title: 'Not found' }, gone);
    await settle();
    await vi.waitFor(() => {
      expect(el.textContent).toContain('This title is unavailable');
    });
    expect(frame.addresses.filter((address) => address !== 'about:blank')).toEqual([]);
  });
});

describe('how a start looks', () => {
  const illustration = testImage('art', { kind: 'illustration' });
  const illustrated = {
    ...work,
    media: { logo: null, gallery: [testImage('screenshot'), illustration] },
  };
  const bar = (el: HTMLElement) =>
    el.querySelector('[role="progressbar"]')?.getAttribute('aria-valuenow');

  it('shows the picture and how much has loaded until the work is ready', async () => {
    let now = 1_000;
    vi.spyOn(performance, 'now').mockImplementation(() => now);
    const { launch, work: frame, el, find, settle, next, http } = setup();
    await launch(illustrated);
    await frame.start();
    await frame.say('loading', { progress: 0.25 });
    await settle();
    expect(bar(el)).toBe('25');
    expect(find('work-illustration')!.getAttribute('src')).toBe(
      illustration.renditions.preview!.url
    );
    expect(find('work-starting')!.getAttribute('role')).toBe('status');
    expect(frame.frame.classList.contains('work-starting')).toBe(true);
    // An engine focuses its own canvas while it starts.
    expect(frame.frame.hasAttribute('inert')).toBe(false);
    expect(frame.frame.tabIndex).toBe(-1);

    now = 3_456.4;
    await frame.say('ready');
    await settle();
    expect(find('work-starting')).toBeNull();
    expect(frame.frame.classList.contains('work-starting')).toBe(false);
    const { request } = await next(report);
    expect(request.body).toMatchObject({ device: 'computer', loadMilliseconds: 2_456 });

    // It can load again, for a next level. That counts as no second start.
    await frame.say('loading', { progress: 0.5 });
    await settle();
    expect(bar(el)).toBe('50');
    await frame.say('ready');
    await settle();
    expect(find('work-starting')).toBeNull();
    http.expectNone(report);
  });

  it('lets a person look at a work that never says that it is ready', async () => {
    const { launch, work: frame, find, fixture, http } = setup();
    await launch(illustrated);
    await frame.start();
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    await frame.say('loading', { progress: 0.5 });
    fixture.detectChanges();
    expect(find('show-work')).toBeNull();
    await vi.advanceTimersByTimeAsync(30_000);
    fixture.detectChanges();
    find('show-work')!.click();
    fixture.detectChanges();
    expect(find('work-starting')).toBeNull();
    http.expectNone(report);
  });

  it.each([
    ['play', 1],
    ['listen', 0],
  ])('counts a start once, and only of what is played: %s', async (action, count) => {
    const { launch, work: frame } = setup();
    const record = vi.spyOn(TestBed.inject(BrowserActions), 'count');
    await launch({ ...work, action });
    expect(record).not.toHaveBeenCalledWith('work_started');
    await frame.start();
    await frame.say('ready');
    expect(record.mock.calls.filter(([name]) => name === 'work_started')).toHaveLength(count);
    TestBed.inject(HttpTestingController).match(report);
  });

  it('keeps playing when the report cannot be recorded', async () => {
    const { launch, work: frame, next, settle, el } = setup();
    await launch();
    await frame.start();
    await frame.say('ready');
    (await next(report)).flush(null, { status: 503, statusText: 'Service Unavailable' });
    await settle();
    expect(el.querySelector('app-title-unavailable')).toBeNull();
    expect(frame.frame.classList.contains('work-starting')).toBe(false);
  });
});

describe('the keyboard', () => {
  it('goes to the work once it can be seen', async () => {
    const { frame, play } = setup();
    const focus = vi.spyOn(frame, 'focus').mockImplementation(() => {
      expect(frame.classList.contains('work-starting')).toBe(false);
    });
    await play();
    await vi.waitFor(() => expect(focus).toHaveBeenCalledWith({ preventScroll: true }));
  });

  it('stays where the person put it on the page', async () => {
    const { el, play } = setup();
    const link = el.querySelector('a')!;
    link.focus();
    await play();
    await new Promise((done) => setTimeout(done));
    expect(document.activeElement).toBe(link);
  });
});

describe('comments', () => {
  it('open over the work, which stands still meanwhile', async () => {
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }))
    );
    const { el, frame, play, next, settle, work: running } = setup({ guest: true });
    await play();
    el.querySelector<HTMLButtonElement>('.player-tab')!.click();
    await settle();
    el.querySelector<HTMLButtonElement>('[aria-label="Comments"]')!.click();
    await settle();
    (await next('/api/works/w-1/comments')).flush({
      comments: 0,
      enabled: true,
      canManage: false,
      items: [],
      nextCursor: null,
    });
    await settle();
    expect(el.querySelector('app-discussion')).not.toBeNull();
    expect(frame.hasAttribute('inert')).toBe(true);
    el.querySelector<HTMLButtonElement>('[aria-label="Close"]')!.click();
    await settle();
    expect(el.querySelector('app-discussion')).toBeNull();
    expect(el.querySelector('iframe')).toBe(frame);
    expect(running.addresses).toHaveLength(3);
    await vi.waitFor(() => {
      expect(document.activeElement).toBe(frame);
      expect(running.events.map(({ event }) => event)).toEqual(['pause', 'resume']);
    });
  });
});

describe('sound', () => {
  it('is off for the work when the person turns it off', async () => {
    const { play, find, next, work: frame } = setup();
    await play();
    expect(frame.welcome).toMatchObject({ sound: true });
    find('sound')!.click();
    (await next('/api/settings/player.sound')).flush(null);
    await vi.waitFor(() =>
      expect(frame.events.at(-1)).toEqual({ event: 'sound', with: { on: false } })
    );
    localStorage.clear();
  });
});

describe('a person who comes back from another tab', () => {
  function tabs() {
    const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
    return (away: boolean) => {
      hidden.mockReturnValue(away);
      document.dispatchEvent(new Event('visibilitychange'));
    };
  }

  it('finds the work paused, with the focus outside of it', async () => {
    const { frame, find, play, settle, work: running } = setup();
    const away = tabs();
    await play();
    await vi.waitFor(() => expect(document.activeElement).toBe(frame));
    away(true);
    await settle();
    away(false);
    await settle();
    const paused = find('work-paused')!;
    expect(paused.textContent).toContain('Shift+Tab');
    expect(document.activeElement).toBe(paused.querySelector('button'));
    // It can’t take the focus back.
    expect(frame.inert).toBe(true);
    await running.ask('nothing.here');
    expect(running.events.at(-1)!.event).toBe('pause');

    paused.querySelector('button')!.click();
    await settle();
    expect(find('work-paused')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(frame));
    await running.ask('nothing.here');
    expect(running.events.at(-1)!.event).toBe('resume');
  });

  it('still hears what plays on out of sight, and has the focus on a button of the page', async () => {
    const { frame, find, play, settle } = setup();
    const away = tabs();
    await play({ ...work, file: { ...file, uses: ['background-sound'] } });
    await vi.waitFor(() => expect(document.activeElement).toBe(frame));
    away(true);
    away(false);
    await settle();
    expect(find('work-paused')).toBeNull();
    expect(document.activeElement).toBe(find('sound'));
  });

  it('gets the keys into a work that was still loading', async () => {
    const { frame, find, launch, settle, work: running } = setup();
    const away = tabs();
    await launch();
    await running.start();
    away(true);
    away(false);
    await running.say('ready');
    await settle();
    expect(find('work-paused')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(frame));
  });
});

describe('player fullscreen', () => {
  it('enters and leaves fullscreen without replacing or relaunching the game', async () => {
    const { fixture, frame, play, work: running } = setup();
    await play();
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
    const exit = surface.querySelector<HTMLButtonElement>('[aria-label="Exit fullscreen"]')!;
    expect(exit.textContent).toContain('Exit fullscreen');
    expect(exit.closest('.player-toolbar')?.textContent).toContain(work.title);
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
    expect(surface.querySelector('.player-toolbar')).toBeNull();
    // The work may keep every key for itself: with the keyboard, this was the way out of it.
    expect(frame.inert).toBe(true);
    const resume = surface.querySelector<HTMLButtonElement>('app-work-paused button')!;
    expect(document.activeElement).toBe(resume);
    resume.click();
    await fixture.whenStable();
    await vi.waitFor(() => expect(document.activeElement).toBe(frame));
    expect(frame.inert).toBe(false);
    expect(surface.querySelector('button')).toBeNull();
    expect(surface.querySelector('iframe')).toBe(frame);
    expect(frame.classList.contains('work-starting')).toBe(false);
    expect(running.addresses).toHaveLength(3);
  });

  it('fills the window instead when the browser rejects fullscreen', async () => {
    const { fixture, frame, play, work: running } = setup();
    await play();
    const surface = frame.parentElement!;
    Object.defineProperty(surface, 'requestFullscreen', {
      value: vi.fn().mockRejectedValue(new Error('Not permitted')),
    });
    fixture.nativeElement.querySelector('.player-heading button').click();
    await fixture.whenStable();
    expect(surface.classList.contains('work-player-maximized')).toBe(true);
    expect(document.documentElement.classList.contains('player-maximized')).toBe(true);
    expect(fixture.nativeElement.querySelector('[role="alert"]')).toBeNull();
    expect(document.activeElement).toBe(frame);
    expect(fixture.nativeElement.querySelector('iframe')).toBe(frame);
    expect(running.addresses).toHaveLength(3);

    const exit = surface.querySelector<HTMLButtonElement>('[aria-label="Exit fullscreen"]')!;
    expect(exit.textContent).toContain('Exit fullscreen');
    exit.click();
    await fixture.whenStable();
    expect(surface.classList.contains('work-player-maximized')).toBe(false);
    expect(document.documentElement.classList.contains('player-maximized')).toBe(false);
    expect(document.activeElement).toBe(frame);
  });

  it('fills the window where the Fullscreen API is missing, until Esc', async () => {
    const { fixture, frame, play } = setup();
    await play();
    const surface = frame.parentElement!;
    Object.defineProperty(surface, 'requestFullscreen', { value: undefined });
    fixture.nativeElement.querySelector('.player-heading button').click();
    await fixture.whenStable();
    expect(surface.classList.contains('work-player-maximized')).toBe(true);

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await fixture.whenStable();
    expect(surface.classList.contains('work-player-maximized')).toBe(false);
    expect(document.documentElement.classList.contains('player-maximized')).toBe(false);
  });

  it('stops filling the window when the player leaves the page', async () => {
    const { fixture, frame, play } = setup();
    await play();
    Object.defineProperty(frame.parentElement!, 'requestFullscreen', { value: undefined });
    fixture.nativeElement.querySelector('.player-heading button').click();
    await fixture.whenStable();
    fixture.destroy();
    expect(document.documentElement.classList.contains('player-maximized')).toBe(false);
  });

  it('ignores a delayed fullscreen rejection after the player signs out', async () => {
    const { fixture, frame, isAuthenticated, play } = setup();
    await play();
    let rejectFullscreen!: (error: Error) => void;
    const request = new Promise<void>((_, reject) => (rejectFullscreen = reject));
    Object.defineProperty(frame.parentElement!, 'requestFullscreen', { value: () => request });
    fixture.nativeElement.querySelector('.player-heading button').click();
    isAuthenticated.set(false);
    await fixture.whenStable();
    rejectFullscreen(new Error('Not permitted'));
    await fixture.whenStable();
    expect(document.documentElement.classList.contains('player-maximized')).toBe(false);
    expect(frame.parentElement?.querySelector('.player-toolbar')).toBeNull();
  });
});

describe('the size of the frame', () => {
  it('can change on a phone between all the room and the shape it is made for', async () => {
    const { el, frame, play, settle, work: running } = setup();
    await play({ ...work, layout: 'wide' });
    const section = el.querySelector('.player-page')!;
    const toggle = section.querySelector<HTMLButtonElement>('.player-ratio')!;
    expect(section.classList.contains('player-fit')).toBe(true);
    expect(toggle.textContent?.trim()).toBe('16:9');
    toggle.click();
    await settle();
    expect(section.classList.contains('player-fit')).toBe(false);
    expect(toggle.textContent?.trim()).toBe('Fill');
    toggle.click();
    await settle();
    expect(section.classList.contains('player-fit')).toBe(true);
    expect(section.querySelector('iframe')).toBe(frame);
    expect(running.addresses).toHaveLength(3);
    expect(document.activeElement).toBe(frame);
  });

  it.each([
    ['tall', '9:16'],
    ['wide', '16:9'],
    ['any', undefined],
    [undefined, undefined],
  ] as const)('is what the file says: %s', async (layout, ratio) => {
    const { el, play } = setup();
    await play({ ...work, layout });
    expect(el.querySelector('.player-page')!.getAttribute('data-layout')).toBe(layout ?? 'any');
    expect(el.querySelector('.player-ratio')?.textContent?.trim()).toBe(ratio);
  });
});

describe('an account that changes', () => {
  it('ends the play', async () => {
    const { play, el, frame, isAuthenticated, settle, work: running } = setup();
    await play();
    isAuthenticated.set(false);
    await settle();
    expect(running.addresses.at(-1)).toBe('about:blank');
    expect(frame.parentElement!.classList.contains('hidden')).toBe(true);
    running.loaded();
    await settle();
    expect(frame.classList.contains('work-starting')).toBe(true);
    expect(el.textContent).toContain('Your sign-in session ended.');
  });

  it('gets nothing of a save that was still on its way', async () => {
    const { play, find, userId, settle, next, work: running } = setup();
    await play();
    const answered = vi.fn();
    void running.ask('saves.save', { slot: 'main', data: 1, revision: null }).then(answered);
    const pending = await next(services);
    userId.set('somebody');
    await settle();
    pending.flush({ result: { slot: 'main', revision: 1, savedAt: '2026-01-01T02:30:00Z' } });
    await settle();
    expect(find('save-status')).toBeNull();
    expect(answered).not.toHaveBeenCalled();
  });
});

describe('rooms', () => {
  const room = '0f8fad5b-d9cb-469f-a165-70867728950e';
  const other = '7c9e6679-7425-40de-944b-e07fc1f90ae7';
  const launch: Launch = {
    ...testLaunch,
    contents: { ...testLaunch.contents, uses: [ROOMS] },
  };
  const together: WorkView = { ...work, file: { ...file, uses: [ROOMS] } };

  it.each([
    [room, { roomId: room }],
    ['lobby', null],
    [`${room}&x`, null],
  ])('tell the work of the invitation %s', async (value, invitation) => {
    const { play, work: running } = setup({ query: { room: value } });
    await play(together, launch);
    expect(await running.ask(`${ROOMS}.invitation`)).toEqual(invitation);
  });

  it('are nothing for a work that doesn’t name them', async () => {
    const { play, work: running } = setup();
    await play();
    expect(running.welcome!['services']).not.toContain(ROOMS);
    expect(await running.ask(`${ROOMS}.invitation`)).toHaveProperty('error');
  });

  it('open one dialog with the link into the room, and return to the work', async () => {
    const { play, find, settle, frame, work: running } = setup();
    await play(together, launch);
    expect(await running.ask(`${ROOMS}.invite`, { roomId: 'lobby' })).toEqual({ error: 'invalid' });
    expect(await running.ask(`${ROOMS}.invite`, { roomId: room })).toBeNull();
    await settle();
    const share = vi.spyOn(TestBed.inject(LinkSharing), 'share').mockResolvedValue('copied');
    find('room-invitation')!.querySelector<HTMLButtonElement>('[data-testid="share"]')!.click();
    expect(share).toHaveBeenCalledWith({
      title: work.title,
      text: 'Play Test game with me:',
      url: `/u/ada/test-game/open?room=${room}`,
    });
    // The work can't put another one on top.
    expect(await running.ask(`${ROOMS}.invite`, { roomId: other })).toEqual({ error: 'busy' });
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await settle();
    expect(find('room-invitation')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(frame));
  });

  it('ask a guest to sign in first, or to play without joining', async () => {
    const {
      next,
      button,
      find,
      login,
      settle,
      work: running,
    } = setup({
      guest: true,
      query: { room },
    });
    (await next(page)).flush(together);
    await settle();
    expect(find('start-room')).not.toBeNull();
    button('Sign in').click();
    expect(login).toHaveBeenCalledWith();
    button('Play without joining').click();
    (await next(launches)).flush({ ...launch, canSave: false });
    await running.start();
    await settle();
    expect(find('start-room')).toBeNull();
  });
});

describe('what the page says about progress', () => {
  const saved = { slot: 'main', revision: 1, savedAt: '2026-01-01T02:30:00Z', savedBy: '1.0.0' };
  const save = { slot: 'main', data: { level: 5 }, revision: null };
  const status = async (player: ReturnType<typeof setup>, text: string) =>
    vi.waitFor(() => {
      player.fixture.detectChanges();
      expect(player.find('save-status')?.textContent).toContain(text);
    });
  /** Asks for something of the account, and answers it. */
  async function ask(
    player: ReturnType<typeof setup>,
    request: string,
    given: object,
    reply: (request: ReturnType<HttpTestingController['expectOne']>) => void
  ) {
    const answer = player.work.ask(request, given);
    reply(await player.next(services));
    return answer;
  }
  const refused = (code: string) => (request: ReturnType<HttpTestingController['expectOne']>) =>
    request.flush({ code }, { status: 409, statusText: 'Conflict' });

  it('is when it was saved, and that a tab isn’t to be closed before that', async () => {
    const player = setup();
    await player.play();
    await status(player, 'Nothing saved yet');
    const none = await ask(player, 'saves.load', { slot: 'main' }, (request) =>
      request.flush({ result: null })
    );
    expect(none).toBeNull();
    await status(player, 'Progress saves to your account');

    const answer = player.work.ask('saves.save', save);
    const request = await player.next(services);
    await status(player, 'Saving…');
    expect(warns()).toBe(true);
    // Within the app it may be left: the save goes on behind the next page.
    expect(player.fixture.componentInstance.canLeave()).toBe(true);
    request.flush({ result: saved });
    expect(await answer).toEqual(saved);
    await status(player, 'Saved to your account');
    expect(player.el.querySelector('time')?.dateTime).toBe(saved.savedAt);
    expect(warns()).toBe(false);
  });

  it('is that another device saved something else, until this one is through', async () => {
    const player = setup();
    await player.play();
    expect(await ask(player, 'saves.save', save, refused('conflict'))).toEqual({
      error: 'conflict',
    });
    await status(player, 'Save conflict');
    await ask(player, 'saves.save', { ...save, slot: 'other' }, (request) =>
      request.flush({ result: { ...saved, slot: 'other' } })
    );
    await status(player, 'Save conflict');

    const guard = player.fixture.componentInstance.canLeave();
    const decide = vi.fn();
    if (guard !== true) guard.subscribe(decide);
    await vi.waitFor(() => {
      player.fixture.detectChanges();
      expect(player.el.querySelector('[role="alertdialog"]')).not.toBeNull();
    });
    player.el.querySelector<HTMLButtonElement>('[role="alertdialog"] [autofocus]')!.click();
    expect(decide).toHaveBeenCalledWith(false);

    await ask(player, 'saves.save', save, (request) => request.flush({ result: saved }));
    await status(player, 'Saved to your account');
  });

  it('is that it couldn’t be read, because playing on would replace it', async () => {
    const player = setup();
    await player.play();
    const failed = await ask(player, 'saves.load', { slot: 'main' }, (request) =>
      request.error(new ProgressEvent('network'))
    );
    expect(failed).toEqual({ error: 'failed' });
    await status(player, 'Load failed');
    expect(warns()).toBe(true);
    await ask(player, 'saves.load', { slot: 'main' }, (request) =>
      request.flush({ result: { ...saved, data: 1 } })
    );
    await status(player, 'Save found');
    expect(warns()).toBe(false);
  });

  it('is that a visitor’s stays here, and can be thrown away for a fresh start', async () => {
    const player = setup({ guest: true });
    await player.play();
    expect(await player.work.ask('saves.load', { slot: 'main' })).toBeNull();
    await status(player, 'Progress stays on this device');
    expect(player.el.textContent).toContain('Your progress stays in this browser');
    await player.work.ask('saves.save', save);
    await status(player, 'Saved on this device');
    expect(await player.work.ask('person.get')).toEqual({ name: null });

    player.button('Start fresh').click();
    player.fixture.detectChanges();
    player.find('confirm')!.click();
    expect(player.work.addresses.at(-1)).toBe('about:blank');
    (await player.next(launches)).flush({ ...testLaunch, canSave: false });
    expect(await TestBed.inject(DeviceProgressStore).offer('w-1', 'member')).toBeNull();
    await player.work.start();
    await player.work.say('ready');
    await status(player, 'Nothing saved yet');
  });

  it('is nothing for a work that keeps none', async () => {
    const player = setup({ guest: true });
    const contents = { ...testLaunch.contents, uses: ['fullscreen'] };
    await player.play(work, { ...testLaunch, contents });
    expect(player.find('save-status')).toBeNull();
    expect(player.el.textContent).not.toContain('progress');
  });

  it('is an achievement, once', async () => {
    const player = setup();
    await player.play();
    await ask(player, 'achievements.unlock', { id: 'first' }, (request) =>
      request.flush({ result: { id: 'first', unlockedAt: saved.savedAt, new: true } })
    );
    await player.settle();
    expect(player.el.querySelector('app-achievement-notice')!.textContent).toContain('First steps');
  });
});
