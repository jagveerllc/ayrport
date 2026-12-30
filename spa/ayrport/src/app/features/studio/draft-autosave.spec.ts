import { HttpTestingController } from '@angular/common/http/testing';
import { Injector, runInInjectionContext } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DraftNoteComponent } from './draft-note';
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
      providers: [provideRouter([]), provideTestConfig(), provideTestApi(), provideStubAuth(auth)],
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

  it('pins both revisions on save, snapshot, and deletion following our own release', async () => {
    const opening = draft.open();
    http.expectOne(url).flush(null, {
      status: 204,
      statusText: 'No Content',
      headers: { 'X-Ayrport-Release-Revision': '9007199254740993' },
    });
    await opening;
    write(text('mine', { releaseId: 'v1' }));
    const saving = draft.flushAndSnapshot('scene-1');
    await wait();
    const put = http.expectOne({ method: 'PUT', url });
    expect(put.request.headers.get('If-Ayrport-Release-Revision')).toBe('9007199254740993');
    put.flush({ revision: 'one' });
    const snapshot = (await saving)!;
    expect(snapshot).toMatchObject({
      revision: 'one',
      releaseId: 'v1',
      releaseRevision: '9007199254740993',
      selection: 'scene-1',
    });
    expect(draft.isCurrent(snapshot, 'scene-1')).toBe(true);
    expect(draft.isCurrent(snapshot, 'scene-2')).toBe(false);
    now = text('changed without notifying autosave');
    expect(draft.isCurrent(snapshot, 'scene-1')).toBe(false);
    draft.acceptOwnRelease();
    write(null);
    await wait(2000);
    const remove = http.expectOne({ method: 'DELETE', url: url + '?revision=one' });
    expect(remove.request.headers.get('If-Ayrport-Release-Revision')).toBe('9007199254740994');
    remove.flush(null);
  });

  it('snapshots identical delayed notifications and preserves typing during an acceptance', async () => {
    const opening = draft.open();
    http.expectOne(url).flush(null, { headers: { 'X-Ayrport-Release-Revision': '3' } });
    await opening;
    write(text('original'));
    const saving = draft.flushAndSnapshot('selection');
    await wait();
    draft.changed();
    await answer({ revision: 'one' });
    const snapshot = (await saving)!;
    expect(snapshot.revision).toBe('one');
    const install = vi.fn();
    const accepted = draft.accept(
      snapshot,
      () => 'selection',
      () => text('proposal'),
      install
    );
    await wait();
    write(text('still typing'));
    const request = await answer({ revision: 'two' });
    expect(request.content).toEqual({ words: 'proposal' });
    expect(await accepted).toBe(false);
    expect(install).not.toHaveBeenCalled();
    expect(now?.content).toEqual({ words: 'still typing' });
    expect(draft.state()).toBe('conflict');
    await wait(60_000);
    http.expectNone(url);
  });

  it('cannot snapshot a failed save, changed text during a save, or a conflict', async () => {
    const opening = draft.open();
    http.expectOne(url).flush(null, { headers: { 'X-Ayrport-Release-Revision': '3' } });
    await opening;
    write(text('mine'));
    let saving = draft.flushAndSnapshot();
    await wait();
    await answer({}, 503);
    expect(await saving).toBeNull();
    saving = draft.flushAndSnapshot();
    await wait();
    write(text('more'));
    await answer({ revision: 'one' });
    expect(await saving).toBeNull();
    saving = draft.flushAndSnapshot();
    await wait();
    await answer({ code: 'draft-conflict' }, 409);
    expect(await saving).toBeNull();
    expect(draft.state()).toBe('conflict');
  });

  it('detects a newer version at reopen and keeps the comparison conditional on what was reviewed', async () => {
    const opening = draft.open();
    http
      .expectOne(url)
      .flush(
        { ...text('old'), revision: 'one', releaseRevision: '3' },
        { headers: { 'X-Ayrport-Release-Revision': '4' } }
      );
    await opening;
    expect(draft.state()).toBe('conflict');
    write(text('mine'));
    const comparison = draft.compare();
    http
      .expectOne(url)
      .flush(
        { ...text('theirs'), revision: 'two' },
        { headers: { 'X-Ayrport-Release-Revision': '5' } }
      );
    await wait();
    http.expectOne('/api/games/g/releases').flush([{ id: 'v5' }]);
    const result = await comparison;
    expect(result).toMatchObject({
      mine: { words: 'mine' },
      other: { draft: { content: { words: 'theirs' } } },
      releases: [{ id: 'v5' }],
    });
    const save = draft.keepMine(result.other);
    await wait();
    const request = http.expectOne({ method: 'PUT', url });
    expect(request.request.headers.get('If-Ayrport-Release-Revision')).toBe('5');
    expect(request.request.body.revision).toBe('two');
    request.flush({ code: 'draft-conflict' }, { status: 409, statusText: 'Conflict' });
    await save;
    expect(draft.state()).toBe('conflict');
  });

  it('offers both exact version previews when a build started first but finished last', async () => {
    draft.state.set('conflict');
    write(text('mine', { releaseId: 'B' }));
    const fixture = TestBed.createComponent(DraftNoteComponent);
    fixture.componentRef.setInput('draft', draft);
    fixture.componentRef.setInput('written', true);
    fixture.componentRef.setInput('saved', true);
    fixture.componentRef.setInput('game', { id: 'g', kind: 'story' });
    fixture.componentRef.setInput('workspaceSlug', 'arcade');
    fixture.detectChanges();
    const page: HTMLElement = fixture.nativeElement;
    page.querySelector<HTMLButtonElement>('[data-testid=draft-conflict] button')!.click();
    http.expectOne(url).flush({ ...text('theirs', { releaseId: 'A' }), revision: 'two' });
    await wait();
    http.expectOne('/api/games/g/releases').flush([
      { id: 'B', version: '2', createdAt: '2026-05-02T01:00:00Z' },
      { id: 'A', version: '1', createdAt: '2026-05-01T01:00:00Z' },
    ]);
    await wait();
    fixture.detectChanges();
    const entries = [...page.querySelectorAll('[data-testid=compare-versions] li')];
    expect(entries).toHaveLength(2);
    expect(entries[0].textContent).toContain('Local draft started here');
    expect(entries[1].textContent).toContain('Shared draft started here');
    for (const [index, id] of ['B', 'A'].entries()) {
      const entry = entries[index];
      const link = entry.querySelector('a')!;
      expect(link.textContent).toContain('Preview version ' + id);
      expect(link.getAttribute('href')).toBe(
        '/stories/g/read?preview=true&release=' + id + '&workspace=arcade'
      );
      expect(entry.querySelector('time')?.textContent).toBeTruthy();
    }
    expect(draft.state()).toBe('conflict');
  });

  it('does not commit an in-flight file transfer after an account change', async () => {
    write(text('private', { files: new Map([['a', new Blob(['secret'])]]) }));
    await wait(2000);
    auth.user.set({ ...auth.user()!, sub: 'other' });
    http.expectOne(url + '/files/a').flush(null);
    await wait();
    http.expectNone(url);
  });
});
