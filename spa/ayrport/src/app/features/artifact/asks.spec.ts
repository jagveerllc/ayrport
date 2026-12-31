import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Announcer } from '@jagveerllc/platform/ui';
import { provideTestInstance } from '@/core/instance.testing';
import { type Ask, Asks, about, money } from './asks';
import { drawnAsk, readyAsk as ready, testAsk as ask, testPrices as prices } from './asks.testing';
import type { FileChange } from './change';
import type { ArtifactProject } from './project';
import type { Change, ProjectSession } from './project-session';

const url = '/api/workspaces/ws/works/w/draft/asks';
const before = 'one\ntwo\nthree\n';
const change: FileChange = { path: 'main.js', before, after: 'one\n2\nthree\n' };
function setup(asks: Ask[] = []) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideTestInstance({
        aiModels: [
          { id: 'plain', name: 'Plain', usageMultiplier: 1, default: true },
          { id: 'large', name: 'Large', usageMultiplier: 3 },
        ],
      }),
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const project = signal<ArtifactProject | null>({ files: [{ path: 'main.js', text: before }] });
  const activity = signal('');
  const state = signal('saved');
  const snapshot = { revision: 'r1', releaseRevision: '3' };
  const draft = {
    state,
    flush: vi.fn(() => Promise.resolve()),
    flushAndSnapshot: vi.fn(() => Promise.resolve<typeof snapshot | null>(snapshot)),
    conflictAt: vi.fn(),
  };
  const session = {
    base: '/api/workspaces/ws/works/w',
    project,
    draft,
    locked: () => !!activity(),
    expired: signal(false),
    preview: { hold: vi.fn(), held: signal('It waits.') },
    edit: vi.fn((next: Change) => project.set(next.project)),
  };
  const announce = vi.spyOn(TestBed.inject(Announcer), 'announce').mockReturnValue();
  const it = TestBed.runInInjectionContext(() => new Asks(session as unknown as ProjectSession));
  const settle = async (ms = 0) => {
    await vi.advanceTimersByTimeAsync(ms);
    TestBed.tick();
    await vi.advanceTimersByTimeAsync(0);
  };
  const list = (all: Ask[] = asks) => ({
    enabled: true,
    plays: true,
    plan: prices(0.02),
    make: prices(0.08),
    change: prices(0.02),
    asks: all.map((one) => ({ ask: one, costUsd: 0.02 })),
  });
  return {
    it,
    http,
    project,
    activity,
    draft,
    session,
    announce,
    settle,
    list,
    text: () => (project()!.files[0] as { text: string }).text,
    load: async () => {
      void it.load();
      http.expectOne({ method: 'GET', url }).flush(list());
      await settle();
    },
    found: async (one: Ask, changes: FileChange[] = [change]) => {
      http.expectOne({ method: 'GET', url: `${url}/${one.id}` }).flush({
        ask: one,
        costUsd: 0.02,
        changes: one.state === 'Working' ? [] : changes,
      });
      await settle();
    },
    decided: async (outcome: string, id = 'a1') => {
      const put = http.expectOne({ method: 'PUT', url: `${url}/${id}/outcome` });
      expect(put.request.body).toEqual({ outcome });
      put.flush(null);
      await settle();
      http.expectOne({ method: 'GET', url }).flush(list());
      await settle();
    },
  };
}

describe('What people ask the AI model for', () => {
  beforeEach(() => void vi.useFakeTimers());
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    vi.useRealTimers();
  });

  it('sends the saved draft, follows the model, and takes its change into the files', async () => {
    const { it, http, load, settle, found, decided, text, draft, announce } = setup();
    await load();
    expect(it.price('Change')).toEqual({ model: 'plain', about: 0.02, most: 0.08 });
    it.brief.set(' Write it as a digit. ');
    it.open.set({ path: 'main.js', from: 2, to: 2 });
    void it.send('Change');
    await settle();
    const post = http.expectOne({ method: 'POST', url });
    expect(post.request.body).toEqual({
      kind: 'Change',
      brief: 'Write it as a digit.',
      revision: 'r1',
      releaseRevision: '3',
      model: null,
      open: { path: 'main.js', from: 2, to: 2 },
    });
    post.flush(ask());
    await settle();
    expect([it.brief(), it.open(), it.busy(), it.running()?.id]).toEqual(['', null, true, 'a1']);
    await settle(2000);
    await found(ask({ step: 'Playing' }));
    expect(announce).toHaveBeenLastCalledWith('Playing it on a wide screen and on a phone…');
    await settle(2000);
    await found(ready());
    expect(announce).toHaveBeenLastCalledWith('It is a digit now.');
    expect(text()).toBe('one\n2\nthree\n');
    expect(draft.flush).toHaveBeenCalled();
    await decided('Kept');
    expect(it.all()[0].ask.outcome).toBe('Kept');
    expect(it.busy()).toBe(false);
  });

  it.each([
    [false, 1, 'It waits.'],
    [true, 0, ''],
  ])('lets a preview wait that the test got no answer from (%s)', async (started, held, reason) => {
    const played = {
      screens: [{ screen: 'phone' as const, started, end: null }],
      errors: [],
      repairs: 0,
    };
    const { load, found, decided, session } = setup([ready({ test: played })]);
    await load();
    await found(ready({ test: played }));
    await decided('Kept');
    expect(session.preview.hold).toHaveBeenCalledTimes(held);
    expect(session.preview.held()).toBe(reason);
  });

  it('undoes a change and brings it back, beside what somebody wrote since', async () => {
    const { it, load, settle, project, text, decided, http } = setup([ready({ outcome: 'Kept' })]);
    project.set({ files: [{ path: 'main.js', text: 'one\n2\nthree\nfour\n' }] });
    await load();
    void it.undo(it.all()[0].ask);
    http
      .expectOne(`${url}/a1`)
      .flush({ ask: ready({ outcome: 'Kept' }), costUsd: 0.02, changes: [change] });
    await settle();
    expect(text()).toBe('one\ntwo\nthree\nfour\n');
    await decided('Undone');
    void it.bringBack(it.all()[0].ask);
    await settle();
    expect(text()).toBe('one\n2\nthree\nfour\n');
    await decided('Kept');
  });

  it('says that the model made a file for as long as a change of it is in there', async () => {
    const mark = 'compositeWithTrainedAlgorithmicMedia';
    const marked = JSON.stringify({ files: [{ path: 'main.js', digitalSourceType: mark }] });
    const wrote = (id: string, minute: number) =>
      ready({
        id,
        outcome: 'Kept',
        createdAt: `2026-12-31T10:0${minute}:00Z`,
        files: [{ path: 'main.js', added: 1, removed: 1 }],
      });
    const { it, http, load, settle, project, decided } = setup([wrote('a1', 1), wrote('a2', 2)]);
    // Only the first one had to say it.
    const first = [
      { path: 'ayr.json', before: '{}', after: marked },
      { path: 'main.js', before, after: 'one\n2\nthree\n' },
    ];
    const second = [{ path: 'main.js', before: first[1].after, after: 'one\n2\n3\n' }];
    project.set({
      files: [
        { path: 'ayr.json', text: marked },
        { path: 'main.js', text: second[0].after },
      ],
    });
    const texts = () => project()!.files.map((file) => (file as { text: string }).text);
    const read = async (id: string, changes: FileChange[]) => {
      http
        .expectOne({ method: 'GET', url: `${url}/${id}` })
        .flush({ ask: wrote(id, 1), costUsd: 0.02, changes });
      await settle();
    };
    await load();
    void it.undo(it.all()[0].ask);
    await read('a1', first);
    expect(texts()).toEqual([marked, 'one\ntwo\n3\n']);
    await decided('Undone', 'a1');
    void it.undo(it.all()[1].ask);
    await read('a2', second);
    expect(texts()).toEqual(['{}', before]);
    await decided('Undone', 'a2');
    void it.bringBack(it.all()[1].ask);
    await settle();
    expect(texts()).toEqual([marked, 'one\ntwo\n3\n']);
    await decided('Kept', 'a2');
  });

  it('asks which one stays when the same lines were changed', async () => {
    const { it, load, settle, project, text, decided, found, session } = setup([ready()]);
    project.set({ files: [{ path: 'main.js', text: 'one\nTWO\nthree\n' }] });
    await load();
    await found(ready());
    expect(it.clash()).toMatchObject({ outcome: 'Kept', files: ['main.js'] });
    expect(session.edit).not.toHaveBeenCalled();
    expect(it.busy()).toBe(true);
    void it.decide(false);
    await settle();
    await decided('Undone');
    expect(text()).toBe('one\nTWO\nthree\n');
    void it.bringBack(it.all()[0].ask);
    await settle();
    void it.decide(true);
    await settle();
    expect(text()).toBe(change.after);
    await decided('Kept');
  });

  it('waits while the files are being built, and says nothing is taken over before it is saved', async () => {
    const { load, settle, found, activity, draft, text, http, it } = setup([ready()]);
    activity.set('Building');
    await load();
    expect(text()).toBe(before);
    draft.flush.mockImplementation(() => {
      draft.state.set('failed');
      return Promise.resolve();
    });
    activity.set('');
    await settle();
    await found(ready());
    expect(text()).toBe(change.after);
    http.expectNone({ method: 'PUT', url: `${url}/a1/outcome` });
    expect(it.all()[0].ask.outcome).toBeNull();
  });

  it('gives the page that asked a moment to take its own change over', async () => {
    const { load, settle, found, text, http, it, list } = setup([ask()]);
    await load();
    await settle(2000);
    await found(ready());
    expect(text()).toBe(before);
    await settle(2000);
    await found(ready({ outcome: 'Kept' }));
    http.expectOne({ method: 'GET', url }).flush(list());
    expect(text()).toBe(before);
    expect(it.running()).toBeNull();
  });

  it('keeps the words when a request can’t begin, and says why', async () => {
    const { it, load, settle, http, draft } = setup();
    await load();
    it.brief.set('More light.');
    void it.send('Change');
    await settle();
    http
      .expectOne({ method: 'POST', url })
      .flush({ code: 'draft-conflict' }, { status: 409, statusText: 'Conflict' });
    await settle();
    expect(it.brief()).toBe('More light.');
    expect(it.problem()).not.toBe('');
    expect(draft.conflictAt).toHaveBeenCalled();
    draft.flushAndSnapshot.mockResolvedValue(null);
    draft.state.set('failed');
    void it.send('Change');
    await settle();
    expect(it.busy()).toBe(false);
  });

  it('stops, and keeps what a failed one says', async () => {
    const { it, load, settle, http, found, text } = setup([ask()]);
    await load();
    void it.stop();
    http.expectOne({ method: 'DELETE', url: `${url}/a1` }).flush(null);
    await settle();
    await found(ask({ state: 'Failed', step: null, code: 'stopped', note: 'Stopped.' }), []);
    http.expectOne({ method: 'GET', url }).flush({ enabled: true, asks: [] });
    expect(it.all()[0].ask).toMatchObject({ state: 'Failed', note: 'Stopped.' });
    expect(text()).toBe(before);
  });

  it('puts the words of a failed one back into the box, unless there are others', async () => {
    const { it, load, settle, http, found } = setup();
    const failed = { state: 'Failed', step: null, note: 'Try again.' } as const;
    await load();
    for (const [id, written, left] of [
      ['a1', '', 'Write it as a digit.'],
      ['a2', 'And larger.', 'And larger.'],
    ]) {
      it.brief.set('Write it as a digit.');
      void it.send('Change');
      await settle();
      http.expectOne({ method: 'POST', url }).flush(ask({ id }));
      await settle();
      expect(it.brief()).toBe('');
      it.brief.set(written);
      await settle(2000);
      await found(ask({ id, ...failed }), []);
      http.expectOne({ method: 'GET', url }).flush({ enabled: true, asks: [] });
      await settle();
      expect(it.brief()).toBe(left);
    }
  });

  it('says that a picture is here, and fills in its form again when there is none', async () => {
    const { it, load, settle, http, found, announce, session } = setup();
    await load();
    const wish = {
      shape: 'wide' as const,
      clear: false,
      like: [],
      change: null,
      styles: false,
    };
    for (const id of ['a1', 'a2']) {
      it.nextPicture.set({ ...wish, brief: 'A fox asleep.' });
      void it.draw();
      await settle();
      const post = http.expectOne({ method: 'POST', url });
      expect(post.request.body).toMatchObject({
        kind: 'Picture',
        brief: 'A fox asleep.',
        picture: wish,
      });
      post.flush(ask({ id, kind: 'Picture', brief: 'A fox asleep.', picture: wish }));
      await settle();
      expect(it.nextPicture().brief).toBe('');
      it.mode.set('words');
      await settle(2000);
      if (id === 'a1') {
        await found(drawnAsk({ id }), []);
        expect(announce).toHaveBeenLastCalledWith(
          'The picture is here. Look at it before you use it.'
        );
        expect(it.mode()).toBe('words');
      } else {
        const note = 'Ask in other words.';
        await found(drawnAsk({ id, state: 'Failed', note, made: undefined }), []);
        expect(it.nextPicture().brief).toBe('A fox asleep.');
        expect([it.mode(), it.brief()]).toEqual(['picture', '']);
      }
      http.expectOne({ method: 'GET', url }).flush({ enabled: true, asks: [] });
      await settle();
    }
    // Nothing goes into the work before somebody has looked at it.
    expect(session.edit).not.toHaveBeenCalled();
  });

  it('asks again after a while when the server doesn’t answer, and forgets one that is gone', async () => {
    const { it, load, settle, http } = setup([ask()]);
    await load();
    await settle(2000);
    http.expectOne(`${url}/a1`).flush(null, { status: 429, statusText: 'Too many' });
    await settle(6000);
    http.expectOne(`${url}/a1`).flush(null, { status: 404, statusText: 'Not found' });
    await settle();
    expect(it.all()).toEqual([]);
  });

  it('plans an idea as soon as its title is there', async () => {
    const { it, http, settle, list } = setup();
    void it.begin('A lighthouse in a storm.');
    http.expectOne({ method: 'GET', url }).flush(list());
    await settle();
    const { request } = http.expectOne({ method: 'POST', url });
    expect(request.body).toMatchObject({ kind: 'Plan', brief: 'A lighthouse in a storm.' });
  });
});

it('says amounts as people do', () => {
  expect([0, 0.004, 0.0214, 0.994, 0.996, 1.2].map(money)).toEqual([
    '',
    'less than 1¢',
    '2¢',
    '99¢',
    '$1.00',
    '$1.20',
  ]);
  const price = (about: number) => ({ model: 'plain', about, most: 1 });
  expect([about(price(0.08)), about(price(0.001)), about(price(0)), about(null)]).toEqual([
    ', about 8¢',
    ', less than 1¢',
    '',
    '',
  ]);
});
