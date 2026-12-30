import { HttpTestingController } from '@angular/common/http/testing';
import { Injector, runInInjectionContext } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import {
  StubAuthProvider,
  provideStubAuth,
  provideTestApi,
  provideTestConfig,
} from '@jagveerllc/platform/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { type Draft, DraftAutosave } from './draft-autosave';

const url = '/api/games/g/draft';

describe('DraftAutosave', () => {
  let http: HttpTestingController;
  let auth: StubAuthProvider;
  let draft: DraftAutosave;
  let now: Draft | null;
  const sendAll = vi.fn();
  beforeEach(() => {
    vi.useFakeTimers();
    auth = new StubAuthProvider().signIn();
    TestBed.configureTestingModule({
      providers: [provideTestConfig(), provideTestApi(), provideStubAuth(auth)],
    });
    http = TestBed.inject(HttpTestingController);
    now = null;
    sendAll.mockReset();
    draft = runInInjectionContext(
      TestBed.inject(Injector),
      () =>
        new DraftAutosave(
          () => '/api/games/g',
          () => now,
          sendAll
        )
    );
  });
  afterEach(() => {
    vi.useRealTimers();
    http.verify();
  });

  const wait = (ms = 0) => vi.advanceTimersByTimeAsync(ms);
  const text = (words: string, more: Partial<Draft> = {}): Draft => ({
    content: { words },
    releaseId: null,
    ...more,
  });
  const write = (next: Draft | null) => {
    now = next;
    draft.changed();
  };
  /** Answers the save that is waiting. */
  const answer = async (body: object, status = 200) => {
    const request = http.expectOne({ method: 'PUT', url });
    request.flush(body, { status, statusText: 'x' });
    await wait();
    return request.request.body as Draft & { revision: string | null; files: string[] };
  };

  it('saves the latest words, one request at a time, each after the one before it', async () => {
    write(text('a'));
    write(text('ab'));
    http.expectNone(url);
    await wait(2000);
    write(text('abc'));
    await wait(5000);
    // The first hasn't been answered yet.
    expect(await answer({ revision: 'one' })).toEqual({ ...text('ab'), revision: null, files: [] });
    expect(draft.unsaved()).toBe(true);
    expect(await answer({ revision: 'two' })).toMatchObject({ revision: 'one' });
    expect(draft.state()).toBe('saved');

    // Nothing is sent twice, and nothing is left once a version has it.
    write(text('abc'));
    await wait(5000);
    write(null);
    await wait(2000);
    http.expectOne({ method: 'DELETE', url: url + '?revision=two' }).flush(null);
    await wait();
    expect(draft.state()).toBe('none');
  });

  it('stops when the draft changed somewhere else, until somebody decides', async () => {
    write(text('mine'));
    await wait(2000);
    await answer({ code: 'draft-conflict' }, 409);
    expect([draft.state(), draft.unsaved()]).toEqual(['conflict', true]);
    write(text('mine too'));
    await wait(60_000);

    void draft.keepMine();
    http.expectOne({ method: 'GET', url }).flush({ content: {}, releaseId: null, revision: 'x' });
    await wait();
    expect(await answer({ revision: 'y' })).toMatchObject({ ...text('mine too'), revision: 'x' });
    expect(draft.state()).toBe('saved');
  });

  it('tries again by itself after a passing fault, and waits for a change after a refusal', async () => {
    write(text('a'));
    await wait(2000);
    await answer({}, 503);
    expect(draft.state()).toBe('failed');
    await wait(15_000);
    await answer({ detail: 'The workspace storage limit has been reached.' }, 402);
    expect(draft.problem()).toBe('The workspace storage limit has been reached.');
    await wait(60_000);
    write(text('b'));
    await wait(2000);
    await answer({ revision: 'one' });
    expect([draft.state(), draft.problem()]).toEqual(['saved', '']);
  });

  it('sends each file once before the draft that names it, and all of them when some are missing', async () => {
    const [old, added] = [new Blob(['old']), new Blob(['added'])];
    const send = async (hash: string) => {
      const request = http.expectOne({ method: 'PUT', url: `${url}/files/${hash}` });
      request.flush(null);
      await wait();
      return request.request.body as Blob;
    };
    write(text('a', { releaseId: 'r1', files: new Map([['f2', added]]) }));
    await wait(2000);
    expect(await send('f2')).toBe(added);
    expect(await answer({ revision: 'one' })).toMatchObject({ releaseId: 'r1', files: ['f2'] });

    // Somebody deleted the version that the rest of the files were in.
    const files = new Map([
      ['f1', old],
      ['f2', added],
    ]);
    sendAll.mockImplementation(() => void (now = text('b', { files })));
    write(text('b', { releaseId: 'r1', files: new Map([['f2', added]]) }));
    await wait(2000);
    await answer({ code: 'draft-files-missing' }, 409);
    await send('f1');
    await send('f2');
    expect(await answer({ revision: 'two' })).toMatchObject({
      releaseId: null,
      files: ['f1', 'f2'],
      revision: 'one',
    });
  });

  it('saves at once for somebody who leaves, and nothing for somebody else who signs in', async () => {
    write(text('a'));
    let left = false;
    void draft.leave().then(() => (left = true));
    await wait();
    expect(left).toBe(false);
    await answer({ revision: 'one' });
    expect(left).toBe(true);

    write(text('b'));
    auth.user.set({ ...auth.user()!, sub: 'someone-else' });
    await wait(60_000);
  });
});
