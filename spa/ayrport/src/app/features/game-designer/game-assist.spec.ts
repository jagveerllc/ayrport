import { HttpClient } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { UPLOAD_HTTP } from '@jagveerllc/platform/http';
import { StubAuthProvider, provideStubAuth, provideTestApi } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { DesignPage } from './design.page';
import { By } from '@angular/platform-browser';
import { checkProposal, proposedProject, settings, type Proposal } from './assist-edits';
import { GameAssist } from './game-assist';
import { KitPlay } from './kit-play';
import { starter as ember } from './ember';
import { starter as lantern } from './lantern';
import { problems, type GameProject } from './project';

const base = '/api/workspaces/ws_1/games/g-1';
const path = base + '/draft';
const url = path + '/suggestions';
const hash = 'f'.repeat(64);
const offer = {
  enabled: true,
  actions: ['tune', 'starter'],
  provider: 'Example',
  disclosure: 'Test service',
  notice: 'notice',
};

async function render(project: GameProject = ember()) {
  TestBed.configureTestingModule({
    imports: [DesignPage],
    providers: [
      provideRouter([]),
      provideTestApi({ workspaces: () => TestBed.inject(WorkspaceService) }),
      { provide: UPLOAD_HTTP, useExisting: HttpClient },
      provideTestInstance({ projectsEnabled: true }),
      provideStubAuth(new StubAuthProvider().signIn()),
      provideTestWorkspaces([testWorkspace({ id: 'ws_1', slug: 'mine' })]),
      {
        provide: ActivatedRoute,
        useValue: { snapshot: { paramMap: convertToParamMap({ gameId: 'g-1' }) } },
      },
    ],
  });
  const fixture = TestBed.createComponent(DesignPage);
  const http = TestBed.inject(HttpTestingController);
  const root = fixture.nativeElement as HTMLElement;
  const saved = {
    releaseId: 'version',
    revision: 'first',
    releaseRevision: '3',
    files: [hash],
    content: project,
  };
  const tick = async () => {
    await new Promise((done) => setTimeout(done));
    fixture.detectChanges();
  };
  fixture.detectChanges();
  http.expectOne(base).flush({ id: 'g-1', kind: 'game', title: 'My game' });
  http.expectOne(path).flush(saved, { headers: { 'X-Ayrport-Release-Revision': '3' } });
  await tick();
  http.expectOne(base + '/releases').flush([]);
  await tick();
  const page = root.querySelector<HTMLElement>('app-game-assist')!;
  const changed = vi.fn();
  const assist = fixture.debugElement.query(By.directive(GameAssist))
    .componentInstance as GameAssist;
  assist.changed.subscribe(changed);
  const button = (label: string) =>
    [...root.querySelectorAll('button')].find((b) => b.textContent.trim() === label)!;
  const click = (label: string) => {
    button(label).click();
    fixture.detectChanges();
  };
  const field = (selector: string, value: string, event = 'change') => {
    const item = page.querySelector<HTMLInputElement>(selector)!;
    item.value = value;
    item.dispatchEvent(new Event(event));
    fixture.detectChanges();
  };
  const ask = async () => {
    field('textarea', 'Make this easier with one thumb', 'input');
    click('Send for suggestion');
    await tick();
    return http.expectOne({ method: 'POST', url });
  };
  const suggestStarter = async () => {
    field('select', 'starter');
    const request = await ask();
    expect(request.request.body.settings).toBeUndefined();
    expect(request.request.body.levelId).toBeUndefined();
    request.flush({
      requestId: request.request.body.requestId,
      action: 'starter',
      kit: 'ember-v1',
      edits: [],
    });
    fixture.detectChanges();
  };
  const practice = () =>
    fixture.debugElement.query(By.directive(KitPlay)).componentInstance as KitPlay;
  http.expectNone(url);
  click('Game assistance');
  http.expectOne({ method: 'GET', url }).flush(offer);
  fixture.detectChanges();
  return {
    http,
    fixture,
    page,
    tick,
    button,
    click,
    field,
    ask,
    practice,
    changed,
    suggestStarter,
  };
}

describe('Private game assistance', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  it('compares one-thumb geometry, validates partial selection and installs the group after conditional save', async () => {
    const original = ember();
    const { http, fixture, page, tick, button, click, field, ask, practice, changed } =
      await render(original);
    field('select:has(option[value="dusk"])', 'dusk');
    page.querySelector<HTMLInputElement>('input[type=checkbox]')!.click();
    fixture.detectChanges();
    const request = await ask();
    const body = request.request.body;
    expect(body).toMatchObject({
      kind: 'game',
      notice: 'notice',
      action: 'tune',
      levelId: 'dusk',
      revision: 'first',
      releaseRevision: '3',
    });
    for (const privateValue of [
      hash,
      'Dusk Slalom',
      'grip',
      'seed',
      'assets',
      'hint',
      'markers',
      'fingerprint',
    ])
      expect(JSON.stringify(body)).not.toContain(privateValue);
    request.flush({
      requestId: body.requestId,
      action: 'tune',
      kit: 'ember-v1',
      edits: [
        { field: 'thumb', value: 1 },
        { field: 'assist', value: 1 },
        { field: 'gate', target: 'gate-1', value: 0 },
        { field: 'width', target: 'gate-1', value: 60 },
        { field: 'bend', target: 'bend-2', value: 4 },
      ],
    });
    fixture.detectChanges();
    expect(page.querySelectorAll('svg polyline')).toHaveLength(2);
    click('Play before');
    expect(practice().level()).toBe('dusk');
    expect(practice().project()).toEqual(original);
    http.expectOne('/api/studio/kits/ember-v1').flush(null, { status: 404, statusText: 'Offline' });
    click('Play after');
    expect(practice().project().levels[2]).toMatchObject({ controls: 'one-thumb', assist: true });
    http.expectOne('/api/studio/kits/ember-v1').flush(null, { status: 404, statusText: 'Offline' });
    const boxes = page.querySelectorAll<HTMLInputElement>('input[type=checkbox]');
    boxes[2].click();
    fixture.detectChanges();
    expect(button('Apply selected changes').disabled).toBe(true);
    expect(page.textContent).toContain('fit inside the track');
    boxes[2].click();
    boxes[4].click();
    fixture.detectChanges();
    click('Apply selected changes');
    await tick();
    expect(changed).not.toHaveBeenCalled();
    const put = http.expectOne({ method: 'PUT', url: path });
    expect(put.request.headers.get('If-Ayrport-Release-Revision')).toBe('3');
    expect(put.request.body).toMatchObject({
      revision: 'first',
      releaseId: 'version',
      files: [hash],
    });
    const next = put.request.body.content;
    expect(next.levels[2].markers[0]).toMatchObject({ x: 0, width: 60 });
    expect(next.levels[2].points).toEqual(original.levels[2].points);
    expect(next.levels[0]).toEqual(original.levels[0]);
    expect(problems(next)).toEqual([]);
    put.flush({ revision: 'second' });
    await tick();
    expect(changed).toHaveBeenCalledExactlyOnceWith({ action: 'tune', project: next });
    expect(original).toEqual(ember());
    click('Undo');
    click('Save draft');
    await tick();
    const undo = http.expectOne({ method: 'PUT', url: path });
    expect(undo.request.body).toEqual({
      content: original,
      releaseId: 'version',
      files: [hash],
      revision: 'second',
    });
    undo.flush({ revision: 'third' });
    await tick();
  });

  it('sends a brief alone and picks the local starter without changing the project on rejection', async () => {
    const { suggestStarter, click, page, changed } = await render(lantern());
    await suggestStarter();
    expect(page.textContent).toContain('Ember');
    click('Reject');
    expect(page.querySelector('select')!.value).toBe('starter');
    expect(changed).not.toHaveBeenCalled();
  });

  it('keeps attachments and restores the version base when undoing a starter replacement', async () => {
    const { suggestStarter, click, tick, http, changed } = await render(lantern());
    await suggestStarter();
    click('Replace with starter');
    await tick();
    expect(changed).not.toHaveBeenCalled();
    const put = http.expectOne({ method: 'PUT', url: path });
    expect(put.request.body).toEqual({
      content: ember(),
      releaseId: null,
      files: [hash],
      revision: 'first',
    });
    put.flush({ revision: 'second' });
    await tick();
    expect(changed).toHaveBeenCalledExactlyOnceWith({ action: 'starter', project: ember() });
    for (const action of ['Undo', 'Redo']) {
      click(action);
      click('Save draft');
      await tick();
      const write = http.expectOne({ method: 'PUT', url: path });
      expect(write.request.body).toMatchObject({
        content: action === 'Undo' ? lantern() : ember(),
        releaseId: action === 'Undo' ? 'version' : null,
        files: [hash],
      });
      write.flush({ revision: action });
      await tick();
    }
  });

  it('drops late results after another edit', async () => {
    const { click, ask, fixture, page, changed } = await render(lantern());
    const request = await ask();
    click('Duplicate');
    request.flush({
      requestId: request.request.body.requestId,
      action: 'tune',
      kit: 'ember-v1',
      edits: [{ field: 'grip', value: 8 }],
    });
    fixture.detectChanges();
    expect(page.textContent).toContain('draft or selection changed');
    expect(changed).not.toHaveBeenCalled();
  });

  it('rejects invented and unreviewed targets, preserving room links and seed', () => {
    const before = lantern();
    const sent = settings(before, 'summit').slice(1);
    const reply: Proposal = {
      requestId: 'id',
      action: 'tune',
      kit: before.kit,
      edits: [{ field: 'timer', target: 'open', value: 20 }],
    };
    const changes = checkProposal(reply, 'id', 'tune', before, sent);
    const result = proposedProject(
      before,
      'summit',
      reply,
      changes.map((c) => c.next)
    );
    const expected = lantern();
    expected.levels[1].rules[0].seconds = 20;
    expect(result).toEqual(expected);
    expect(() =>
      checkProposal(
        { ...reply, edits: [{ field: 'timer', target: 'missing', value: 20 }] },
        'id',
        'tune',
        before,
        sent
      )
    ).toThrow();
    expect(() =>
      checkProposal({ ...reply, edits: [{ field: 'jump', value: 13 }] }, 'id', 'tune', before, sent)
    ).toThrow();
  });
});
