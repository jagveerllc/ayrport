import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { RIGHTS, SANDBOX } from '@/core/work/launch';
import { TestWork, testLaunch } from '@/core/work/work.testing';
import { MAX_AGE, PreviewLaunchService, canStartAhead, mayLoadAhead } from './preview-launch';
import { LOAD_TIME } from './preview-run';

const card = { workId: 'orbit', preview: 'stars' };
const launch = {
  ...testLaunch,
  canSave: false,
  preview: { id: 'stars', mode: 'challenge', title: 'Stars', seconds: 20 },
};
const path = '/api/works/orbit/launch';
const shown = `/api/works/orbit/launches/${launch.launchId}/shown`;

function setup() {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideTestInstance()],
  });
  vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
  const service = TestBed.inject(PreviewLaunchService);
  const http = TestBed.inject(HttpTestingController);
  const mount = document.body.appendChild(document.createElement('div'));
  const ahead = (start = false) => {
    service.prepare(card, 'member', undefined, start);
    const frame = document.querySelector<HTMLIFrameElement>('[data-testid="preview-ahead"]')!;
    return { frame, work: new TestWork(frame), request: http.expectOne(path) };
  };
  return { service, http, mount, ahead };
}

describe('what may load before anybody asks for it', () => {
  const connection = (about: object) => ({
    connection: Object.assign(new EventTarget(), about),
  });
  it('is nothing where data is scarce or costs money, or without memory for it', () => {
    expect(mayLoadAhead({})).toBe(true);
    for (const device of [
      { onLine: false },
      { deviceMemory: 1 },
      connection({ saveData: true }),
      connection({ metered: true }),
      connection({ effectiveType: 'slow-2g' }),
      connection({ downlink: 1 }),
    ])
      expect(mayLoadAhead(device)).toBe(false);
  });

  it('runs only where a second work has room', () => {
    expect(canStartAhead({ deviceMemory: 8, hardwareConcurrency: 8 })).toBe(true);
    expect(canStartAhead({ deviceMemory: 4, hardwareConcurrency: 8 })).toBe(false);
    expect(canStartAhead({ hardwareConcurrency: 16 })).toBe(false);
  });
});

describe('the next preview', () => {
  beforeEach(() => {
    // jsdom has no moves that keep a frame alive.
    Object.defineProperty(Element.prototype, 'moveBefore', {
      configurable: true,
      value: Element.prototype.insertBefore,
    });
  });
  afterEach(() => {
    vi.restoreAllMocks();
    document.body.replaceChildren();
    Reflect.deleteProperty(Element.prototype, 'moveBefore');
    TestBed.inject(HttpTestingController).verify();
  });

  it('is let in out of sight, and moves to its card as it is', async () => {
    const { service, http, mount, ahead } = setup();
    const { frame, work, request } = ahead();
    expect(request.request.body).toEqual({ preview: 'stars', ahead: true });
    expect(frame.getAttribute('sandbox')).toBe(SANDBOX);
    expect(frame.allow).toBe(RIGHTS);
    request.flush(launch);
    await work.letIn();
    expect(work.addresses).toEqual([launch.clean, launch.address]);

    const run = service.open(card, 'member', mount);
    expect(mount.firstChild).toBe(frame);
    expect(frame.dataset['testid']).toBe('preview-frame');
    http.expectOne(shown).flush(null);
    expect(work.addresses).toHaveLength(3);
    run.close();
    expect(frame.isConnected).toBe(false);
    // The browser keeps nothing of it.
    expect(document.querySelector<HTMLIFrameElement>('iframe[hidden]')!.src).toBe(
      new URL('close', launch.address).href
    );
  });

  it('runs ahead paused and without sound where there is room for it', async () => {
    const { service, http, mount, ahead } = setup();
    const { work, request } = ahead(true);
    request.flush(launch);
    await work.start();
    expect(work.welcome).toMatchObject({ preview: 'stars', paused: true, sound: false });
    expect(work.welcome!['services']).toEqual([]);
    await work.say('ready');
    const run = service.open(card, 'member', mount);
    http.expectOne(shown).flush(null);
    expect(run.phase()).toBe('ready');
    run.cover(false);
    run.sound(true);
    await vi.waitFor(() =>
      expect(work.events.map(({ event }) => event)).toEqual(['resume', 'sound'])
    );
    run.close();
  });

  it('counts as seen once its launch is there, when the person was faster', async () => {
    const { service, http, mount, ahead } = setup();
    const { work, request } = ahead();
    const run = service.open(card, 'member', mount);
    http.expectNone(shown);
    request.flush(launch);
    await work.letIn();
    http.expectOne(shown).flush(null);
    run.close();
  });

  it('starts anew for another person, another preview, and when it waited too long', () => {
    const { service, http, mount, ahead } = setup();
    for (const [open, owner, late] of [
      [card, 'somebody', 0],
      [{ ...card, preview: 'moon' }, 'member', 0],
      [card, 'member', MAX_AGE],
    ] as const) {
      const { frame, request } = ahead();
      const now = Date.now();
      const clock = vi.spyOn(Date, 'now').mockReturnValue(now + late);
      const run = service.open(open, owner, mount);
      expect(request.cancelled).toBe(true);
      expect(frame.isConnected).toBe(false);
      expect(http.expectOne(path).request.body).toEqual({ preview: open.preview });
      run.close();
      clock.mockRestore();
    }
  });

  it('is let go when there is no next card', () => {
    const { service, ahead } = setup();
    const { frame, request } = ahead();
    service.prepare(null, 'member');
    expect(request.cancelled).toBe(true);
    expect(frame.isConnected).toBe(false);
  });

  it('isn’t loaded where a frame can’t move', () => {
    Reflect.deleteProperty(Element.prototype, 'moveBefore');
    const { service, http } = setup();
    service.prepare(card, 'member');
    http.expectNone(path);
  });

  it('plays again in a new frame on the same launch', async () => {
    const { service, http, mount } = setup();
    const run = service.open(card, 'member', mount);
    const first = new TestWork(run.frame);
    http.expectOne(path).flush(launch);
    await first.start();
    await first.say('ready');
    await first.say('finished', { result: 'lost' });
    await first.say('finished', { result: 'won' });
    expect(run.end()).toBe('lost');

    const before = run.frame;
    expect(run.again()).toBe(true);
    expect(before.isConnected).toBe(false);
    expect(mount.children).toHaveLength(1);
    expect([run.phase(), run.end()]).toEqual(['loading', null]);
    http.expectNone(path);
    run.close();
    expect(run.again()).toBe(false);
  });

  it('has failed only when nothing more of it comes', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const { service, http, mount } = setup();
    const run = service.open(card, 'member', mount);
    const work = new TestWork(run.frame);
    http.expectOne(path).flush(launch);
    await work.start();
    await work.say('loading', { progress: 0 });
    for (const progress of [0.1, 0.2, 0.3]) {
      vi.advanceTimersByTime(LOAD_TIME - 5000);
      await work.say('loading', { progress });
      expect(run.phase()).toBe('loading');
    }
    vi.advanceTimersByTime(LOAD_TIME - 5000);
    await work.say('loading', { progress: 0.3 });
    vi.advanceTimersByTime(5000);
    expect([run.phase(), run.progress()]).toEqual(['failed', 0.3]);
    run.close();
    vi.useRealTimers();
  });
});
