import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideStubAuth, provideTestApi, StubAuthProvider } from '@jagveerllc/platform/testing';
import { ConfirmService, ToastService } from '@jagveerllc/platform/ui';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { provideTestInstance } from '@/core/instance.testing';
import { DeviceProgressStore } from '@/core/work/device-progress';
import { TestWork, testLaunch } from '@/core/work/work.testing';
import { LaunchSession } from './launch-session';

const title = { id: 'w-1', title: 'Rocket Run' };
const url = '/api/works/w-1/services';
const stored = { slot: 'main', revision: 3, savedAt: '2026-12-20T10:00:00Z', savedBy: '1.0.0' };

function provide({ signedIn = true } = {}) {
  vi.stubGlobal('indexedDB', new IDBFactory());
  vi.stubGlobal('IDBKeyRange', IDBKeyRange);
  const stub = new StubAuthProvider();
  if (signedIn) stub.signIn();
  TestBed.configureTestingModule({
    providers: [LaunchSession, provideTestApi(), provideTestInstance(), provideStubAuth(stub)],
  });
  const http = TestBed.inject(HttpTestingController);
  return {
    http,
    session: TestBed.inject(LaunchSession),
    /** The next request of the format to the account. */
    asked: async (service: string) => {
      const request = await vi.waitFor(() => http.expectOne((one) => one.url === url));
      expect(request.request.body.service).toBe(service);
      return request;
    },
  };
}

afterEach(() => {
  TestBed.inject(HttpTestingController).verify();
  vi.unstubAllGlobals();
});

describe('LaunchSession: progress from before signing in', () => {
  async function setup({ signedIn = true, saved = true } = {}) {
    const all = provide({ signedIn });
    const device = TestBed.inject(DeviceProgressStore);
    if (saved)
      await (await device.services(title.id, testLaunch.contents))!.saves!.save(
        'main',
        { level: 5 },
        null
      );
    const confirm = TestBed.inject(ConfirmService);
    return {
      ...all,
      device,
      confirm,
      left: () => device.offer(title.id, 'somebody else'),
      offer: () => all.session.offerDeviceProgress(title, () => true),
      question: () =>
        vi.waitFor(() => {
          const question = confirm.pending();
          expect(question).not.toBeNull();
          return question!;
        }),
    };
  }

  it('moves it to an account that has none, and takes it off the device', async () => {
    const { offer, question, confirm, asked, left } = await setup();
    const done = offer();
    (await asked('saves.list')).flush({ result: { saves: [] } });
    expect((await question()).confirmLabel).toBe('Move to my account');
    confirm.answer('confirm');
    const save = await asked('saves.save');
    expect(save.request.body.with).toEqual({ slot: 'main', data: { level: 5 }, revision: null });
    save.flush({ result: stored });
    await done;
    expect(await left()).toBeNull();
  });

  it('replaces the account’s own progress only when asked, and only what the person saw', async () => {
    const { offer, question, confirm, asked } = await setup();
    const done = offer();
    (await asked('saves.list')).flush({ result: { saves: [stored] } });
    const question1 = await question();
    expect(question1.message).toContain('Your account has progress from Dec 20, 2026');
    expect(question1.cancelLabel).toBe("Keep my account's");
    confirm.answer('confirm');
    const save = await asked('saves.save');
    expect(save.request.body.with.revision).toBe(3);
    save.flush({ result: { ...stored, revision: 4 } });
    await done;
  });

  it('keeps the account’s progress and leaves the device’s, without asking again', async () => {
    const { offer, question, confirm, asked, left } = await setup();
    const done = offer();
    (await asked('saves.list')).flush({ result: { saves: [stored] } });
    await question();
    confirm.answer('cancel');
    await done;
    expect(await left()).toMatchObject({ saves: [{ data: { level: 5 } }] });
    await offer();
    expect(confirm.pending()).toBeNull();
  });

  it('keeps the device’s progress when the account refuses it, and lets the launch go on', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const { offer, question, confirm, asked, left } = await setup();
    const done = offer();
    (await asked('saves.list')).flush({ result: { saves: [stored] } });
    await question();
    confirm.answer('confirm');
    (await asked('saves.save')).flush(
      { code: 'conflict' },
      { status: 409, statusText: 'Conflict' }
    );
    await done;
    expect(await left()).toMatchObject({ saves: [{ data: { level: 5 } }] });
  });

  it('asks nothing of a guest, or without progress on the device', async () => {
    const guest = await setup({ signedIn: false });
    await guest.offer();
    expect(guest.confirm.pending()).toBeNull();
    TestBed.resetTestingModule();
    const fresh = await setup({ saved: false });
    await fresh.offer();
    expect(fresh.confirm.pending()).toBeNull();
  });
});

describe('LaunchSession: the end of a play', () => {
  async function play() {
    const all = provide();
    const { session } = all;
    const frame = document.createElement('iframe');
    const work = new TestWork(frame);
    const opened = session.open(testLaunch, {
      frame,
      workId: title.id,
      path: '/u/ada/rocket-run',
      name: title.title,
      owner: session.owner(),
      test: true,
      current: () => true,
      events: {
        loading: vi.fn(),
        ready: vi.fn(),
        unlocked: vi.fn(),
        invitation: () => null,
        invite: () => false,
      },
    });
    await work.start();
    expect(await opened).toBe(true);
    await work.say('ready');
    return { ...all, work };
  }

  it('waits for the save that the work still makes', async () => {
    const { session, work, asked } = await play();
    work.answersClosing = false;
    session.ngOnDestroy();
    await vi.waitFor(() => expect(work.events.at(-1)?.event).toBe('closing'));
    void work.ask('saves.save', { slot: 'main', data: 1, revision: 3 });
    const request = await asked('saves.save');
    void work.say('closed');
    const finished = vi.fn();
    void session.finished.then(finished);
    await new Promise((done) => setTimeout(done, 50));
    expect(finished).not.toHaveBeenCalled();
    request.flush({ result: { ...stored, revision: 4 } });
    await session.finished;
    expect(work.addresses.at(-1)).toBe('about:blank');
  });

  it('says when the last progress was lost', async () => {
    const { session, work, asked } = await play();
    const error = vi.spyOn(TestBed.inject(ToastService), 'error');
    void work.ask('saves.save', { slot: 'main', data: 1, revision: 3 });
    const request = await asked('saves.save');
    session.ngOnDestroy();
    request.flush(null, { status: 503, statusText: 'Busy' });
    await session.finished;
    expect(error).toHaveBeenCalledExactlyOnceWith(
      'Your latest progress in Rocket Run may not be saved.'
    );
  });

  it('is at once when the page goes on to something else', async () => {
    const { session, work } = await play();
    session.close(work.frame);
    expect(work.addresses.at(-1)).toBe('about:blank');
  });
});
