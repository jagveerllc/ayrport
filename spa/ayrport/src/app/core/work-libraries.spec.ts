import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { loadWorkLibraries } from './work-libraries';
import { provideTestInstance } from './instance.testing';

const page = 'https://start.games.example.test/__ayr/ahead-1';

function arrive(loadAhead: string | undefined = page, connection?: object) {
  Object.defineProperty(navigator, 'connection', { configurable: true, value: connection });
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideTestInstance({ loadAhead })] });
  TestBed.runInInjectionContext(loadWorkLibraries);
}

const frames = () => [...document.querySelectorAll<HTMLIFrameElement>('iframe[src*="/ahead-"]')];
/** What the page says once it is over. */
const say = (ayrport: string) =>
  window.dispatchEvent(
    new MessageEvent('message', { source: frames()[0]!.contentWindow, data: { ayrport } })
  );

describe('loadWorkLibraries', () => {
  beforeEach(() => localStorage.clear());
  afterEach(() => {
    for (const frame of frames()) frame.remove();
    vi.useRealTimers();
    Reflect.deleteProperty(navigator, 'connection');
  });

  it('opens the page out of sight once a day, and again when it has changed', () => {
    vi.useFakeTimers({ now: new Date('2026-12-24T12:00:00') });
    arrive();
    expect(frames().map(({ src, hidden }) => [src, hidden])).toEqual([[page, true]]);
    window.dispatchEvent(
      new MessageEvent('message', { source: window, data: { ayrport: 'ahead' } })
    );
    expect(frames(), 'another page said it').toHaveLength(1);
    say('ahead');
    expect(frames()).toEqual([]);
    arrive();
    expect(frames()).toEqual([]);
    arrive(page.replace('-1', '-2'));
    expect(frames()).toHaveLength(1);
    say('ahead');
    vi.setSystemTime(new Date('2026-12-25T12:00:00'));
    arrive();
    expect(frames()).toHaveLength(1);
  });

  it('tries again on the next visit when it could not be loaded', () => {
    arrive();
    say('refused');
    expect(frames()).toEqual([]);
    arrive();
    expect(frames()).toHaveLength(1);
  });

  it('leaves scarce data alone, and instances without a shared engine', () => {
    arrive(page, { saveData: true });
    arrive(page, { effectiveType: '3g' });
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [provideTestInstance()] });
    TestBed.runInInjectionContext(loadWorkLibraries);
    expect(frames()).toEqual([]);
    arrive(page, { effectiveType: '4g' });
    expect(frames()).toHaveLength(1);
  });
});
