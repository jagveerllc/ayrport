import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fetchGameLibraries } from './game-libraries';
import { provideTestInstance } from './instance.testing';

const engine = 'https://shared.games.example.test/_shared/abc/library.wasm';

function arrive(gameLibraries = [engine], connection?: object) {
  Object.defineProperty(navigator, 'connection', { configurable: true, value: connection });
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideTestInstance({ gameLibraries })] });
  TestBed.runInInjectionContext(fetchGameLibraries);
}

describe('fetchGameLibraries', () => {
  const read = vi.fn();
  const fetch = vi.fn();
  beforeEach(() => {
    localStorage.clear();
    fetch.mockImplementation(async () => ({ ok: true, body: { pipeTo: read } }));
    vi.spyOn(window, 'fetch').mockImplementation(fetch);
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    fetch.mockReset();
    read.mockReset();
    Reflect.deleteProperty(navigator, 'connection');
  });

  it('reads the engine to its end once a day, and again when there is a new one', async () => {
    vi.useFakeTimers({ now: new Date('2026-12-24T12:00:00') });
    arrive();
    await vi.runAllTimersAsync();
    expect(fetch).toHaveBeenCalledExactlyOnceWith(engine, { priority: 'low' });
    expect(read).toHaveBeenCalledOnce();
    arrive();
    expect(fetch).toHaveBeenCalledTimes(1);
    arrive([engine.replace('abc', 'def')]);
    expect(fetch).toHaveBeenCalledTimes(2);
    vi.setSystemTime(new Date('2026-12-25T12:00:00'));
    arrive();
    expect(fetch).toHaveBeenCalledTimes(3);
  });

  it('tries again on the next visit when it could not be fetched', async () => {
    fetch.mockResolvedValueOnce({ ok: false });
    arrive();
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledTimes(1));
    await Promise.resolve();
    arrive();
    expect(fetch).toHaveBeenCalledTimes(2);
  });

  it('leaves scarce data alone, and instances without a shared engine', () => {
    arrive([engine], { saveData: true });
    arrive([engine], { effectiveType: '3g' });
    arrive([]);
    expect(fetch).not.toHaveBeenCalled();
    arrive([engine], { effectiveType: '4g' });
    expect(fetch).toHaveBeenCalledTimes(1);
  });
});
