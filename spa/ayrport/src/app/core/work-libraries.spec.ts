import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { QUIET, WorkLibraries, needsEngine } from './work-libraries';
import { provideTestInstance } from './instance.testing';

const page = 'https://start.games.example.test/__ayr/ahead-1';
const GAME = { requires: ['wasm', 'webgl2'] };

/** What the page's own observer hears when something has arrived. */
let arrived: () => void = () => undefined;
class Observer {
  constructor(heard: () => void) {
    arrived = heard;
  }
  observe() {}
  disconnect() {
    arrived = () => undefined;
  }
}

/** What has arrived in this visit: size, begin and end. */
type File = [transferSize: number, responseStart: number, responseEnd: number];
/** 600 KB within 480 ms, which is 10 Mbit/s: two at once, a break, and one from the browser's cache. */
const FAST: File[] = [
  [300_000, 100, 340],
  [150_000, 100, 340],
  [150_000, 900, 1140],
  [0, 2000, 9000],
];
let files = FAST;

function visit(loadAhead: string | undefined = page, connection?: object): WorkLibraries {
  Object.defineProperty(navigator, 'connection', { configurable: true, value: connection });
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideTestInstance({ loadAhead })] });
  return TestBed.inject(WorkLibraries);
}

/** A visit to a page that has come to rest. */
function rest(...how: Parameters<typeof visit>): WorkLibraries {
  const libraries = visit(...how);
  libraries.soon();
  vi.advanceTimersByTime(QUIET + 500);
  return libraries;
}

const frames = () => [...document.querySelectorAll<HTMLIFrameElement>('iframe[src*="/ahead-"]')];
/** What the page says once it is over. */
const say = (ayrport: string) =>
  window.dispatchEvent(
    new MessageEvent('message', { source: frames()[0]!.contentWindow, data: { ayrport } })
  );

describe('WorkLibraries', () => {
  beforeEach(() => {
    localStorage.clear();
    vi.useFakeTimers({ now: new Date('2026-12-24T12:00:00') });
    vi.stubGlobal('PerformanceObserver', Observer);
    files = FAST;
    vi.spyOn(performance, 'getEntriesByType').mockImplementation(() =>
      files.map(
        ([transferSize, responseStart, responseEnd]) =>
          ({ transferSize, responseStart, responseEnd }) as PerformanceResourceTiming
      )
    );
  });
  afterEach(() => {
    for (const frame of frames()) frame.remove();
    document.body.replaceChildren();
    vi.useRealTimers();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    Reflect.deleteProperty(navigator, 'connection');
  });

  it('opens the page out of sight once a day, and again when it has changed', () => {
    rest();
    expect(frames().map(({ src, hidden }) => [src, hidden])).toEqual([[page, true]]);
    window.dispatchEvent(
      new MessageEvent('message', { source: window, data: { ayrport: 'ahead' } })
    );
    expect(frames(), 'another page said it').toHaveLength(1);
    say('ahead');
    expect(frames()).toEqual([]);
    rest();
    expect(frames()).toEqual([]);
    rest(page.replace('-1', '-2'));
    expect(frames()).toHaveLength(1);
    say('ahead');
    vi.setSystemTime(new Date('2026-12-25T12:00:00'));
    rest();
    expect(frames()).toHaveLength(1);
  });

  it('waits until nothing has arrived for a while, and for the pictures in view', () => {
    const picture = document.body.appendChild(new Image());
    const complete = vi.spyOn(picture, 'complete', 'get').mockReturnValue(false);
    vi.spyOn(picture, 'getBoundingClientRect').mockReturnValue(new DOMRect(0, 10, 100, 100));
    visit().soon();
    for (let i = 0; i < 5; i++) {
      vi.advanceTimersByTime(QUIET - 500);
      arrived();
    }
    expect(frames(), 'something arrives').toEqual([]);
    vi.advanceTimersByTime(QUIET * 3);
    expect(frames(), 'a picture is on its way').toEqual([]);
    complete.mockReturnValue(true);
    vi.advanceTimersByTime(500);
    expect(frames()).toHaveLength(1);
  });

  it('never begins while something opens', () => {
    const libraries = visit();
    libraries.soon();
    vi.advanceTimersByTime(QUIET - 500);
    libraries.wait();
    vi.advanceTimersByTime(QUIET * 3);
    expect(frames()).toEqual([]);
  });

  it('gives way to a title without the engine, and goes on for one that starts with it', () => {
    const browser = vi.spyOn(navigator, 'userAgent', 'get').mockReturnValue('Firefox/150.0');
    const libraries = rest();
    libraries.opens(GAME);
    expect(frames()).toHaveLength(1);
    libraries.opens({ requires: ['webgl2'] });
    expect(frames()).toEqual([]);
    libraries.opens(GAME);
    expect(frames(), 'at once, because the game asks for it too').toHaveLength(1);
    browser.mockReturnValue(
      'AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15'
    );
    libraries.opens(GAME);
    libraries.opens(GAME);
    expect(frames(), 'Safari would load it twice').toEqual([]);
    expect([GAME, {}, undefined].map(needsEngine)).toEqual([true, false, false]);
  });

  it('has one try a day, and another for a title that needs it', () => {
    rest();
    say('refused');
    expect(frames()).toEqual([]);
    const libraries = rest();
    expect(frames()).toEqual([]);
    libraries.soon(true);
    vi.advanceTimersByTime(QUIET + 500);
    expect(frames()).toHaveLength(1);
    say('ahead');
    libraries.soon(true);
    vi.advanceTimersByTime(QUIET + 500);
    expect(frames(), 'it is there').toEqual([]);
  });

  it('goes by how fast the page came, and by what the browser says only when hardly anything came', () => {
    const slow: File[] = [[600_000, 100, 1100]];
    for (const [arrived, downlink, loads] of [
      [slow, 10, 0],
      [FAST, 1.4, 1],
      [[], 1.4, 0],
      [[], undefined, 0],
      [[], 10, 1],
    ] as const) {
      localStorage.clear();
      files = [...arrived];
      rest(page, { downlink });
      expect(frames(), `${arrived.length} files, ${downlink}`).toHaveLength(loads);
      for (const frame of frames()) frame.remove();
    }
  });

  it('leaves scarce data alone, and instances without a shared engine', () => {
    rest(page, { saveData: true });
    rest(page, { effectiveType: '3g' });
    rest(page, { effectiveType: '4g', type: 'cellular' });
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [provideTestInstance()] });
    TestBed.inject(WorkLibraries).soon(true);
    vi.advanceTimersByTime(QUIET * 3);
    expect(frames()).toEqual([]);
    rest(page, { effectiveType: '4g', type: 'wifi' });
    expect(frames()).toHaveLength(1);
  });
});
