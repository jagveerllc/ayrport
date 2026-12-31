import { firstValueFrom } from 'rxjs';
import { entryAddress } from '@jagveerllc/ayrport-player/serving';
import { LaunchRefused, admit, checkLaunch, enter, forget } from './launch';
import { TestWork, testLaunch } from './work.testing';

const app = 'https://app.example.com';

describe('checkLaunch', () => {
  it('takes a work on an origin of its own', () => {
    expect(checkLaunch(testLaunch, app)).toBe(testLaunch);
    const local = 'http://g-l0123.localhost:8080';
    const launch = { ...testLaunch, origin: local, address: `${local}/__ayr/key/open#ticket=once` };
    expect(checkLaunch(launch, app)).toBe(launch);
  });

  it.each([
    ['the app’s own origin', { origin: app, address: `${app}/__ayr/key/open` }],
    ['an origin with a path', { origin: `${testLaunch.origin}/x` }],
    ['an open connection', { origin: 'http://works.example.net' }],
    ['a script', { origin: 'null', address: 'javascript:alert(1)' }],
    ['a page elsewhere that lets in', { address: 'https://other.example/__ayr/key/open' }],
    ['a page of the app before it', { clean: `${app}/__ayr/clean-1` }],
  ])('refuses %s', (_, changes) => {
    expect(() => checkLaunch({ ...testLaunch, ...changes }, app)).toThrow();
  });

  it('keeps the work’s first page on its origin, whatever the file calls it', () => {
    for (const entry of ['//evil.example/x.html', 'https:x.html', 'a b/ä.html?x=1'])
      expect(new URL(entryAddress(testLaunch.origin, entry)).origin).toBe(testLaunch.origin);
  });
});

describe('admit', () => {
  afterEach(() => vi.useRealTimers());

  function setup() {
    const frame = document.createElement('iframe');
    const work = new TestWork(frame);
    const settled = vi.fn();
    const admitted = firstValueFrom(admit(frame, testLaunch)).then(
      () => settled('in'),
      (error) => settled(error)
    );
    return { frame, work, settled, admitted };
  }

  it('takes away what works left for each other, and is done once the page that lets in has said so and is over', async () => {
    const { frame, work, settled, admitted } = setup();
    expect(work.addresses).toEqual([testLaunch.clean]);
    // The page before belongs to another address than the work's.
    work.post({ ayrport: 'clean' });
    work.loaded();
    await Promise.resolve();
    expect(work.addresses).toHaveLength(1);
    await work.cleaned();
    expect(work.addresses).toEqual([testLaunch.clean, testLaunch.address]);
    work.post({ ayrport: 'open' }, { origin: 'https://evil.example' });
    work.post({ ayrport: 'open' }, { source: window });
    work.loaded();
    await Promise.resolve();
    expect(settled).not.toHaveBeenCalled();
    work.post({ ayrport: 'open' });
    await admitted;
    expect(settled).toHaveBeenCalledWith('in');
    enter(frame, testLaunch);
    expect(work.addresses.at(-1)).toBe(entryAddress(testLaunch.origin, 'index.html'));
  });

  it('says why the frame wasn’t let in', async () => {
    const { work, settled, admitted } = setup();
    await work.cleaned();
    work.post({ ayrport: 'refused', code: 'used' });
    work.loaded();
    await admitted;
    const [error] = settled.mock.calls[0];
    expect(error).toBeInstanceOf(LaunchRefused);
    expect(error.code).toBe('used');
  });

  it('goes on without the page before, and gives up on one that lets nobody in', async () => {
    vi.useFakeTimers();
    const { work, settled, admitted } = setup();
    work.loaded();
    await vi.advanceTimersByTimeAsync(1_000);
    expect(work.addresses).toEqual([testLaunch.clean, testLaunch.address]);
    work.loaded();
    await vi.advanceTimersByTimeAsync(5_000);
    await admitted;
    expect(settled.mock.calls[0][0]).toBeInstanceOf(LaunchRefused);
  });
});

describe('forget', () => {
  it('opens the last page of a start out of sight, until it is there', () => {
    forget(document, testLaunch);
    const frame = document.querySelector<HTMLIFrameElement>('iframe[hidden]')!;
    expect(frame.src).toBe('https://g-l0123.works.example.net/__ayr/key/close');
    frame.dispatchEvent(new Event('load'));
    expect(frame.isConnected).toBe(false);
  });
});
