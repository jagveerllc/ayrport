import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { ToastService } from '@jagveerllc/platform/ui';
import { provideTestInstance } from '@/core/instance.testing';
import type { Launch } from '@/core/work/launch';
import { TestWork, testLaunch } from '@/core/work/work.testing';
import { PreviewFrameComponent } from './preview-frame';

const challenge = { id: 'moon', mode: 'challenge', title: 'Moon', seconds: 20 };
// No preview keeps a save, also for somebody who is signed in.
const launch: Launch = { ...testLaunch, canSave: false, preview: challenge };
const path = '/api/works/game/launch';
const won = `/api/works/game/launches/${launch.launchId}/won`;
const round = (outcome: string) => ({ outcome, seconds: expect.any(Number) });

function setup(inputs: Record<string, unknown> = {}, auth = new StubAuthProvider().signIn()) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideTestInstance(),
      provideStubAuth(auth),
    ],
  });
  const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(PreviewFrameComponent);
  const set = (values: Record<string, unknown>) => {
    for (const [name, value] of Object.entries(values)) fixture.componentRef.setInput(name, value);
    fixture.detectChanges();
  };
  set({
    workId: 'game',
    workTitle: 'Moon base',
    language: 'de',
    preview: 'moon',
    title: 'Moon',
    muted: false,
    ...inputs,
  });
  const el = fixture.nativeElement as HTMLElement;
  const finished = vi.fn();
  fixture.componentInstance.finished.subscribe(finished);
  const request = http.expectOne(path);
  return {
    auth,
    hidden,
    http,
    fixture,
    el,
    set,
    finished,
    work: new TestWork(el.querySelector('iframe')!),
    request,
    /** Lets the work start and say that the person can begin. */
    async play(work: TestWork, given: Launch = launch) {
      request.flush(given);
      await work.start(given);
      await work.say('ready');
      fixture.detectChanges();
    },
  };
}

describe('PreviewFrameComponent', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  it('shows a preview once it can be played, with no service of the account', async () => {
    const preview = setup();
    const { work, request, el } = preview;
    expect(request.request.body).toEqual({ preview: 'moon' });
    expect(work.frame.className).toContain('work-starting');
    expect(el.textContent).toContain('Starting');
    // How far it is is only there to see. A screen reader says it once.
    expect(el.querySelector('[role="status"]')!.textContent).toBe('Loading Moon');
    await preview.play(work);
    expect(work.welcome).toMatchObject({ preview: 'moon', services: [], sound: true });
    expect(await work.ask('saves.list')).toEqual({ error: 'unavailable' });
    expect(work.frame.className).not.toContain('work-starting');
    expect(work.frame.title).toBe('Moon base');
    expect(work.frame.lang).toBe('de');
    expect(el.querySelector('[role="status"]')).toBeNull();
  });

  it('stands still while something covers it or nobody sees it', async () => {
    const preview = setup();
    const { work, set, hidden, fixture } = preview;
    await preview.play(work);
    set({ paused: true });
    hidden.mockReturnValue(true);
    document.dispatchEvent(new Event('visibilitychange'));
    set({ paused: false });
    hidden.mockReturnValue(false);
    document.dispatchEvent(new Event('visibilitychange'));
    fixture.detectChanges();
    set({ muted: true });
    await vi.waitFor(() =>
      expect(work.events.slice(-3).map(({ event }) => event)).toEqual(['pause', 'resume', 'sound'])
    );
  });

  it('says when the person leaves for another tab, and can’t have the focus while it is paused', async () => {
    const preview = setup();
    const { work, set, hidden, fixture } = preview;
    const left = vi.fn();
    fixture.componentInstance.left.subscribe(left);
    const away = (value: boolean) => {
      hidden.mockReturnValue(value);
      document.dispatchEvent(new Event('visibilitychange'));
      fixture.detectChanges();
    };
    away(true);
    away(false);
    expect(left).not.toHaveBeenCalled();
    // Engines focus their own canvas while they start.
    set({ paused: true });
    expect(work.frame.inert).toBeFalsy();
    set({ paused: false });
    await preview.play(work);
    away(true);
    expect(left).toHaveBeenCalledOnce();
    set({ paused: true });
    away(false);
    expect(work.frame.inert).toBe(true);
    away(true);
    expect(left).toHaveBeenCalledOnce();
    away(false);
    set({ paused: false });
    expect(work.frame.inert).toBe(false);
  });

  it('records one win, even when the person goes on at once', async () => {
    const preview = setup();
    const { work, http, fixture, finished } = preview;
    const win = vi.fn();
    fixture.componentInstance.win.subscribe(win);
    await preview.play(work);
    await work.say('finished', { result: 'made-up' });
    fixture.detectChanges();
    http.expectNone(won);
    await work.say('finished', { result: 'won' });
    await work.say('finished', { result: 'lost' });
    fixture.detectChanges();
    const request = http.expectOne(won);
    fixture.destroy();
    expect(request.cancelled).toBe(false);
    request.flush({ previewId: 'p-1', completed: true, firstWin: true });
    expect(win).not.toHaveBeenCalled();
    expect(finished).not.toHaveBeenCalled();
  });

  it('gives the work a moment to show how it went', async () => {
    const preview = setup();
    const { work, http, fixture, finished } = preview;
    await preview.play(work);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    await work.say('finished', { result: 'lost' });
    fixture.detectChanges();
    http.expectNone(won);
    vi.advanceTimersByTime(1700);
    expect(finished).not.toHaveBeenCalled();
    vi.advanceTimersByTime(100);
    expect(finished).toHaveBeenCalledExactlyOnceWith(round('lost'));
    fixture.detectChanges();
    // What is over doesn't go on behind its result.
    await vi.waitFor(() => expect(work.events.at(-1)?.event).toBe('pause'));
  });

  it.each([
    ['a maker’s own test', { test: true }, launch, undefined],
    ['an excerpt', {}, { ...launch, preview: { ...challenge, mode: 'excerpt' } }, undefined],
    ['a visitor', {}, launch, new StubAuthProvider()],
  ])('records no win of %s', async (_, inputs, given, auth) => {
    const preview = setup(inputs, auth);
    await preview.play(preview.work, given);
    await preview.work.say('finished', { result: 'won' });
    preview.fixture.detectChanges();
    preview.http.expectNone(won);
  });

  it('says when a win couldn’t be saved', async () => {
    const preview = setup();
    const warning = vi.spyOn(TestBed.inject(ToastService), 'warning');
    await preview.play(preview.work);
    await preview.work.say('finished', { result: 'won' });
    preview.fixture.detectChanges();
    preview.http.expectOne(won).flush(null, { status: 503, statusText: 'Busy' });
    expect(warning).toHaveBeenCalledOnce();
  });

  it('starts nothing on the app’s own origin, and tries again when it is asked to', () => {
    const { work, request, http, el, fixture } = setup();
    request.flush({ ...launch, origin: location.origin });
    fixture.detectChanges();
    expect(work.addresses).toEqual([]);
    el.querySelector('button')!.click();
    fixture.detectChanges();
    http.expectOne(path).flush(null, { status: 404, statusText: 'Not found' });
    fixture.detectChanges();
    expect(el.textContent).toContain('Try again');
  });
});
