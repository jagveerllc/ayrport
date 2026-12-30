import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
  type TestRequest,
} from '@angular/common/http/testing';
import { signal, type Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { LayoutSuggestions } from './layout-suggestions';
import { NoteSuggestions } from './note-suggestions';

const base = '/api/workspaces/one/games/title';
const draft = base + '/draft';
const url = draft + '/suggestions';
const offer = {
  enabled: true,
  actions: ['layout', 'notes'],
  provider: 'Example',
  disclosure: 'Private',
  notice: 'terms',
};
const layer = { x: 10, y: 20, width: 40, height: 40, fill: null };
const score = { instrument: 'keys', bpm: 120, firstBar: 1, lastBar: 4, lockedBars: [], notes: [] };

function open(type: Type<LayoutSuggestions | NoteSuggestions>) {
  const fixture = TestBed.createComponent(type);
  const http = TestBed.inject(HttpTestingController);
  const layout = type === LayoutSuggestions;
  const selection = signal(layout ? [{ id: 'local', ...layer }] : score);
  const apply = vi.fn();
  const at = signal(0);
  const ref = fixture.componentRef;
  ref.setInput('base', base);
  ref.setInput('revision', 1);
  ref.setInput('editor', { selection, s: { at }, applyEdits: apply, acceptNotes: apply });
  if (layout) ref.setInput('kind', 'graphic');
  fixture.detectChanges();
  const availability = http.expectOne({ method: 'GET', url });
  const root: HTMLElement = fixture.nativeElement;
  const send = async () => {
    availability.flush(offer);
    await fixture.whenStable();
    fixture.detectChanges();
    const brief = root.querySelector('textarea')!;
    brief.value = 'Try a variation';
    brief.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    root.querySelector('button')!.click();
    return http.expectOne({ method: 'GET', url: draft });
  };
  const submit = async () => {
    const check = await send();
    check.flush(
      { revision: 'first', releaseId: 'live' },
      { headers: { 'X-Ayrport-Release-Revision': '2' } }
    );
    return vi.waitFor(() => http.expectOne({ method: 'POST', url }));
  };
  const reply = (post: TestRequest) => {
    post.flush({
      requestId: post.request.body.requestId,
      ...(layout ? { edits: [{ index: 0, x: 20, y: 30 }] } : { notes: [] }),
    });
  };
  const changeSelection = () => selection.set(layout ? [] : { ...score, lastBar: 3 });
  return { fixture, http, availability, send, submit, reply, changeSelection, root, apply, at };
}

describe.each([
  { type: LayoutSuggestions, action: 'layout' },
  { type: NoteSuggestions, action: 'notes' },
])('$action suggestions', ({ type, action }) => {
  beforeEach(() =>
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] })
  );
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('cancels an availability check when closed', () => {
    const { fixture, availability } = open(type);
    fixture.destroy();
    expect(availability.cancelled).toBe(true);
  });

  it('cancels the draft check when closed without sending the selection', async () => {
    const { fixture, send, http } = open(type);
    const check = await send();
    fixture.destroy();
    expect(check.cancelled).toBe(true);
    await fixture.whenStable();
    http.expectNone({ method: 'POST', url });
    expect(fixture.componentInstance['error']()).toBe('');
  });

  it('does not send if closed just as the draft check finishes', async () => {
    const { fixture, send, http } = open(type);
    const check = await send();
    check.flush({ revision: 'first' });
    fixture.destroy();
    await fixture.whenStable();
    http.expectNone({ method: 'POST', url });
  });

  it('requires a new request if the selection changes during the draft check', async () => {
    const { fixture, send, http, changeSelection, root } = open(type);
    const check = await send();
    changeSelection();
    check.flush({ revision: 'first' });
    await fixture.whenStable();
    http.expectNone({ method: 'POST', url });
    fixture.detectChanges();
    expect(root.textContent).toContain('changed');
  });

  it('cancels an outstanding suggestion request when closed', async () => {
    const { fixture, submit } = open(type);
    const post = await submit();
    fixture.destroy();
    expect(post.cancelled).toBe(true);
    await fixture.whenStable();
    expect(fixture.componentInstance['error']()).toBe('');
  });

  it('ignores a reply received just before closing', async () => {
    const { fixture, submit, reply } = open(type);
    reply(await submit());
    fixture.destroy();
    await fixture.whenStable();
    expect(fixture.componentInstance['review']()).toBeNull();
    expect(fixture.componentInstance['error']()).toBe('');
  });

  it('checks the selection again on acceptance before the view updates', async () => {
    const { fixture, submit, reply, root, changeSelection, apply } = open(type);
    reply(await submit());
    await fixture.whenStable();
    fixture.detectChanges();
    changeSelection();
    root.querySelector<HTMLButtonElement>('.btn-primary')!.click();
    expect(apply).not.toHaveBeenCalled();
  });

  it('applies a matching reply only after explicit acceptance', async () => {
    const { fixture, submit, reply, root, apply } = open(type);
    reply(await submit());
    await fixture.whenStable();
    fixture.detectChanges();
    expect(apply).not.toHaveBeenCalled();
    root.querySelector<HTMLButtonElement>('.btn-primary')!.click();
    if (action === 'layout') expect(apply).toHaveBeenCalledWith([{ id: 'local', x: 20, y: 30 }]);
    else expect(apply).toHaveBeenCalledWith(score, [], 'Note suggestions · Example');
  });

  it('sends only the reviewed settings and drops replies after an edit', async () => {
    const { fixture, submit, reply, root } = open(type);
    const post = await submit();
    expect(post.request.body).toEqual({
      requestId: expect.any(String),
      action,
      notice: 'terms',
      brief: 'Try a variation',
      revision: 'first',
      releaseId: 'live',
      releaseRevision: '2',
      ...(action === 'layout' ? { kind: 'graphic', boxes: [layer] } : { kind: 'track', score }),
    });
    fixture.componentRef.setInput('revision', 2);
    reply(post);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(root.textContent).toContain('changed');
    expect(root.querySelector('.btn-primary')).toBeNull();
  });
});

it('rejects a layout suggestion after seeking to a frame with unchanged layer geometry', async () => {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  const { fixture, submit, http, reply, at, root, apply } = open(LayoutSuggestions);
  const post = await submit();
  expect(post.request.body).not.toHaveProperty('at');
  reply(post);
  await fixture.whenStable();
  fixture.detectChanges();
  at.set(500);
  root.querySelector<HTMLButtonElement>('.btn-primary')!.click();
  expect(apply).not.toHaveBeenCalled();
  http.verify();
});
