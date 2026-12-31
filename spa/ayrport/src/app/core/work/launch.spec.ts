import { firstValueFrom } from 'rxjs';
import { entryAddress } from '@jagveerllc/ayrport-player/serving';
import { LaunchRefused, admit, checkLaunch, enter } from './launch';
import { TestWork, testLaunch } from './work.testing';

const app = 'https://app.example.com';

describe('checkLaunch', () => {
  it('takes a work on an origin of its own', () => {
    expect(checkLaunch(testLaunch, app)).toBe(testLaunch);
    const local = 'http://g-l0123.localhost:8080';
    const launch = { ...testLaunch, origin: local, address: `${local}/__launch#ticket=once` };
    expect(checkLaunch(launch, app)).toBe(launch);
  });

  it.each([
    ['the app’s own origin', { origin: app, address: `${app}/__launch` }],
    ['an origin with a path', { origin: `${testLaunch.origin}/x` }],
    ['an open connection', { origin: 'http://works.example.net' }],
    ['a script', { origin: 'null', address: 'javascript:alert(1)' }],
    ['a page elsewhere that lets in', { address: 'https://other.example/__launch' }],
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

  it('is done once the page that lets in has said so and is over', async () => {
    const { frame, work, settled, admitted } = setup();
    expect(work.addresses).toEqual([testLaunch.address]);
    const { origin } = testLaunch;
    // A frame without `src` hands nothing on to a right that names nobody.
    expect(frame.allow).toBe(
      `autoplay ${origin}; fullscreen ${origin}; gamepad ${origin}; picture-in-picture 'none'`
    );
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
    work.post({ ayrport: 'refused', code: 'used' });
    await admitted;
    const [error] = settled.mock.calls[0];
    expect(error).toBeInstanceOf(LaunchRefused);
    expect(error.code).toBe('used');
  });

  it('gives up on a page that says nothing', async () => {
    vi.useFakeTimers();
    const { work, settled, admitted } = setup();
    work.loaded();
    await vi.advanceTimersByTimeAsync(5_000);
    await admitted;
    expect(settled.mock.calls[0][0]).toBeInstanceOf(LaunchRefused);
  });
});
