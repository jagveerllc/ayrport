import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideStubAuth, provideTestApi, StubAuthProvider } from '@jagveerllc/platform/testing';
import { ConfirmService } from '@jagveerllc/platform/ui';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { AutosaveStore } from '@/core/autosave-store';
import { provideTestInstance } from '@/core/instance.testing';
import { LaunchSession } from './launch-session';

const title = { id: 'g-1', title: 'Rocket Run' };
const url = '/api/games/g-1/saves/autosave';
const slot = { slot: 'autosave' };
const account = { data: { level: 9 }, revision: '"a-1"', updatedAt: '2026-12-20T10:00:00Z' };

async function setup({ signedIn = true, saved = true } = {}) {
  vi.stubGlobal('indexedDB', new IDBFactory());
  vi.stubGlobal('IDBKeyRange', IDBKeyRange);
  const stub = new StubAuthProvider();
  if (signedIn) stub.signIn();
  TestBed.configureTestingModule({
    providers: [LaunchSession, provideTestApi(), provideTestInstance(), provideStubAuth(stub)],
  });
  const device = AutosaveStore.forGuest(title.id)!;
  if (saved)
    await device.guestRequest('save', {
      ...slot,
      expectedRevision: null,
      requestKey: 'k',
      data: { level: 5 },
    });
  const session = TestBed.inject(LaunchSession);
  const confirm = TestBed.inject(ConfirmService);
  return {
    device,
    confirm,
    http: TestBed.inject(HttpTestingController),
    offer: () => session.offerDeviceSave(title, () => true),
    question: () =>
      vi.waitFor(() => {
        const question = confirm.pending();
        expect(question).not.toBeNull();
        return question!;
      }),
  };
}

describe('LaunchSession: progress from before signing in', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    vi.unstubAllGlobals();
  });

  it('moves it to an account that has none, and takes it off the device', async () => {
    const { offer, question, confirm, http, device } = await setup();
    const done = offer();
    (await vi.waitFor(() => http.expectOne(url))).flush(
      { code: 'save-not-found' },
      { status: 404, statusText: 'Not Found' }
    );
    expect((await question()).confirmLabel).toBe('Move to my account');
    confirm.answer('confirm');
    const put = await vi.waitFor(() => http.expectOne({ method: 'PUT', url }));
    expect(put.request.body).toEqual({ data: { level: 5 } });
    expect(put.request.headers.get('If-None-Match')).toBe('*');
    put.flush({ revision: '"a-1"' });
    await done;
    expect(await device.guestRequest('loadSave', slot)).toBeNull();
  });

  it('replaces the account’s own progress only when asked, and only what the person saw', async () => {
    const { offer, question, confirm, http } = await setup();
    const done = offer();
    (await vi.waitFor(() => http.expectOne(url))).flush(account);
    const asked = await question();
    expect(asked.message).toContain('Your account has progress from Dec 20, 2026');
    expect(asked.cancelLabel).toBe("Keep my account's");
    confirm.answer('confirm');
    const put = await vi.waitFor(() => http.expectOne({ method: 'PUT', url }));
    expect(put.request.headers.get('If-Match')).toBe(account.revision);
    put.flush({ revision: '"a-2"' });
    await done;
  });

  it('keeps the account’s progress and leaves the device’s, without asking again', async () => {
    const { offer, question, confirm, http, device } = await setup();
    const done = offer();
    (await vi.waitFor(() => http.expectOne(url))).flush(account);
    await question();
    confirm.answer('cancel');
    await done;
    expect(await device.guestRequest('loadSave', slot)).toMatchObject({ data: { level: 5 } });
    await offer();
    expect(confirm.pending()).toBeNull();
  });

  it('keeps the device’s progress when the account refuses it, and lets the launch go on', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const { offer, question, confirm, http, device } = await setup();
    const done = offer();
    (await vi.waitFor(() => http.expectOne(url))).flush(account);
    await question();
    confirm.answer('confirm');
    (await vi.waitFor(() => http.expectOne({ method: 'PUT', url }))).flush(
      { code: 'save-conflict', detail: 'This save changed.' },
      { status: 412, statusText: 'Precondition Failed' }
    );
    await done;
    expect(await device.guestRequest('loadSave', slot)).toMatchObject({ data: { level: 5 } });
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
