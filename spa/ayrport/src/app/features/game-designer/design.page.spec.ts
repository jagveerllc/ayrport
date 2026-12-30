import { readFileSync } from 'node:fs';
import { HttpClient } from '@angular/common/http';
import { HttpTestingController, type TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { UPLOAD_HTTP } from '@jagveerllc/platform/http';
import { StubAuthProvider, provideStubAuth, provideTestApi } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { DesignPage } from './design.page';
import { starter as downhill } from './ember';
import { EmberEditor } from './ember-editor';
import { GameletEditor } from './gamelet-editor';
import { KitPlay } from './kit-play';
import { LanternEditor } from './lantern-editor';
import { starter, type LanternProject } from './lantern';
import type { GameProject } from './project';

const base = '/api/workspaces/ws_1/games/g-1';
const game = { id: 'g-1', kind: 'game', title: 'My game', activeReleaseId: 'r-1' };
const release = { id: 'r-1', createdAt: '2026-02-02T10:00:00Z', version: '1' };
const uploadId = '0f0e0d0c-0b0a-4909-8807-060504030201';
const built = { ...release, id: 'r-2', version: '2' };
const ready = { id: uploadId, status: 'Ready', releaseId: built.id };
const saved = (content: GameProject) => ({
  content,
  revision: 'd-1',
  releaseId: null,
  releaseRevision: '3',
});

async function render(
  content?: GameProject,
  versions: (typeof release)[] = [],
  files: string[] = [],
  options: { remixCredit?: string; paid?: boolean; standalonePreviews?: boolean; kit?: string } = {}
) {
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
        useValue: {
          snapshot: {
            paramMap: convertToParamMap({ gameId: 'g-1' }),
            queryParamMap: convertToParamMap({ kit: options.kit }),
          },
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(DesignPage);
  const page = fixture.nativeElement as HTMLElement;
  const http = TestBed.inject(HttpTestingController);
  const tick = async () => {
    if (vi.isFakeTimers()) await vi.advanceTimersByTimeAsync(0);
    else await new Promise((done) => setTimeout(done));
    fixture.detectChanges();
  };
  fixture.detectChanges();
  http.expectOne(base).flush({ ...game, ...options });
  // An older list must never be paired with the counter returned by a slower draft read.
  http.expectNone(base + '/releases');
  http.expectOne(base + '/draft').flush(content ? { ...saved(content), files } : null, {
    headers: { 'X-Ayrport-Release-Revision': '3' },
  });
  await tick();
  http.expectOne(base + '/releases').flush(versions);
  await tick();
  const find = <T extends HTMLElement>(selector: string) => page.querySelector<T>(selector)!;
  const button = (name: string) =>
    [...page.querySelectorAll('button')].find((b) => b.textContent.trim() === name)!;
  const click = (name: string) => {
    button(name).click();
    fixture.detectChanges();
  };
  const cell = (x: number, y: number) =>
    page.querySelectorAll<HTMLButtonElement>('.cell')[y * 20 + x];
  const paint = (x: number, y: number) => {
    cell(x, y).click();
    fixture.detectChanges();
  };
  const save = async (counter = '3') => {
    click('Save draft');
    await tick();
    const request = http.expectOne({ method: 'PUT', url: base + '/draft' });
    expect(request.request.headers.get('If-Ayrport-Release-Revision')).toBe(counter);
    const body = request.request.body;
    request.flush({ revision: 'd-2' });
    await tick();
    return body;
  };
  const upload = async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) => {
      const path = String(url);
      if (!/^\/(studio-kit\/v1|sdk)\/[a-zA-Z0-9.-]+$/.test(path)) throw new Error(path);
      return new Response(readFileSync('public' + path, 'utf8'));
    });
    click('Save version');
    return vi.waitFor(() => http.expectOne({ method: 'POST', url: base + '/uploads' }), {
      timeout: 3000,
    });
  };
  const processing = async (post?: TestRequest) => {
    const request = post ?? (await upload());
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    request.flush({ id: uploadId, status: 'Processing' });
    await tick();
  };
  const poll = async () => {
    await vi.advanceTimersByTimeAsync(2000);
    return http.expectOne(base + '/uploads/' + uploadId);
  };
  const reconcile = async () => {
    expect(button('Save draft').disabled).toBe(true);
    click('Compare changes');
    http
      .expectOne(base + '/draft')
      .flush(
        { ...saved(downhill()), revision: 'theirs', releaseRevision: '4', releaseId: built.id },
        { headers: { 'X-Ayrport-Release-Revision': '4' } }
      );
    await tick();
    http.expectOne(base + '/releases').flush([built, release]);
    await tick();
    const previews = page.querySelectorAll('[data-testid=compare-versions] a');
    // Even the version active when this page opened may have been superseded.
    expect([...previews].map((link) => link.getAttribute('href'))).toEqual([
      '/games/g-1/play?preview=true&release=r-2',
      '/games/g-1/play?preview=true&release=r-1',
    ]);
    click('Replace shared draft with this page');
    await tick();
    const put = http.expectOne({ method: 'PUT', url: base + '/draft' });
    expect(put.request.headers.get('If-Ayrport-Release-Revision')).toBe('4');
    expect(put.request.body.revision).toBe('theirs');
    put.flush({ revision: 'mine' });
    await tick();
    return put.request.body.content;
  };
  return {
    page,
    fixture,
    http,
    tick,
    find,
    button,
    click,
    cell,
    paint,
    save,
    upload,
    processing,
    poll,
    reconcile,
  };
}

describe('Game design', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
    sessionStorage.clear();
    vi.restoreAllMocks();
  });

  it('keeps editing and restoration but removes model transfers and export for a remix', async () => {
    const { page, button, http, click, tick } = await render(starter(), [release], [], {
      remixCredit: 'River studio',
    });
    expect(page.textContent).toContain('River studio');
    expect(page.querySelector('app-game-assist')).toBeNull();
    for (const action of ['Export private source', 'Export playable ZIP', 'Rebuild playable ZIP'])
      expect(button(action)).toBeUndefined();
    click('Reopen private source');
    http.expectOne(base + '/releases/r-1/source').flush({ content: downhill(), files: [] });
    await tick();
    click('Replace shared draft');
    await tick();
    expect(page.querySelector('app-ember-editor')).toBeTruthy();
    expect(page.textContent).toContain('River studio');
    expect(page.querySelector('app-game-assist')).toBeNull();
  });

  it('selects a starter only before editing and moves a checkpoint with the keyboard', async () => {
    const { click, find, fixture, page, save } = await render(undefined, [], [], {
      kit: 'ember-v1',
    });
    expect(page.querySelector('app-ember-editor')).toBeTruthy();
    click('Lantern · 2D platformer');
    expect(page.querySelector('.board')).toBeTruthy();
    click('Ember · 3D downhill');
    const checkpoint = find<HTMLButtonElement>('button[aria-label*="flag-1"]');
    checkpoint.focus();
    checkpoint.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', shiftKey: true }));
    fixture.detectChanges();
    expect(document.activeElement).toBe(checkpoint);
    expect(checkpoint.getAttribute('aria-label')).toContain('115 m');
    expect(page.querySelector('[aria-label="Starter kit"]')).toBeNull();
    const { content } = await save();
    expect(content.kit).toBe('ember-v1');
    expect(content.levels[0].markers).toContainEqual(
      expect.objectContaining({ id: 'flag-1', z: 115 })
    );
  });

  it.each([
    { kit: 'Ember', make: downhill, remove: 'Delete course' },
    { kit: 'Lantern', make: starter, remove: 'Delete level' },
  ])('keeps old $kit saves from resolving to a replacement level', async ({ make, remove }) => {
    const { click, fixture } = await render(make());
    const editor = fixture.debugElement
      .query(By.directive(GameletEditor))
      .injector.get(GameletEditor);
    click('Duplicate');
    const removed = editor.project().levels[1].id;
    click(remove);
    click('Duplicate');
    const after = editor.project();
    expect(after.levels).toHaveLength(make().levels.length + 1);
    expect(after.levels.map((l) => l.id)).not.toContain(removed);
    expect(after.levels[0].id).toBe(after.challenge.level);
  });

  it('distinguishes a recreated Ember checkpoint from a restored checkpoint', async () => {
    const { click, fixture } = await render(downhill());
    const editor = fixture.debugElement.query(By.directive(EmberEditor)).injector.get(EmberEditor);
    const flags = () =>
      editor
        .project()
        .levels[0].markers.filter((m) => m.kind === 'checkpoint')
        .map((m) => m.id);
    const original = flags();
    click('Add checkpoint');
    const added = flags().find((id) => !original.includes(id));
    expect(added).toBeDefined();
    click('Remove object');
    expect(flags()).toEqual(original);
    click('Undo');
    expect(flags()).toContain(added);
    click('Redo');
    click('Add checkpoint');
    expect(flags()).toHaveLength(original.length + 1);
    expect(flags()).not.toContain(added);
  });

  it.each(['Checkpoint', 'Lantern', 'Door', 'Plate'])(
    'does not reattach old progress or rules to a new %s',
    async (tool) => {
      const { click, paint, fixture } = await render(starter());
      const editor = fixture.debugElement
        .query(By.directive(LanternEditor))
        .injector.get(LanternEditor);
      const placed = () => editor.project().levels[0].entities.find((e) => e.x === 5 && e.y === 5);
      click(tool);
      paint(5, 5);
      const old = placed();
      expect(old?.kind).toBe(tool.toLowerCase());
      click('Erase');
      paint(5, 5);
      expect(placed()).toBeUndefined();
      click(tool);
      paint(5, 5);
      expect(placed()?.kind).toBe(tool.toLowerCase());
      expect(placed()?.id).not.toBe(old?.id);
    }
  );

  it('marks an unreachable gate and tests from the corrected position in low detail', async () => {
    const project = downhill();
    const first = project.levels[0].markers[0];
    Object.assign(first, { z: 5, x: 36, width: 8 });
    const { page, button, find, click, fixture, http } = await render(project);
    expect(page.textContent).toContain('Unreachable gate');
    expect(button('Test from gate').disabled).toBe(true);
    const g = find<HTMLButtonElement>('button[aria-label*="gate-1"]');
    g.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown' }));
    find<HTMLInputElement>('app-ember-editor input[type=checkbox]').click();
    fixture.detectChanges();
    expect(button('Test from gate').disabled).toBe(false);
    click('Test from gate');
    const practice = fixture.debugElement.query(By.directive(KitPlay)).injector.get(KitPlay);
    expect(practice.spawn()).toEqual({ x: 36, y: 6 });
    expect(practice.detail()).toBe('low');
    http.expectOne('/api/studio/kits/ember-v1');
    click('Back to design');
    click('Undo');
    expect(button('Test from gate').disabled).toBe(true);
  });

  it('requires a gamelet win and explicit consent for a paid demo, then revokes it on edit', async () => {
    const { click, fixture, http, find } = await render(downhill(), [], [], { paid: true });
    const check = find<HTMLInputElement>('app-gamelet-editor input[type=checkbox]');
    expect(check.disabled).toBe(true);
    const run = (action: string, won: boolean) => {
      click(action);
      const practice = fixture.debugElement.query(By.directive(KitPlay)).injector.get(KitPlay);
      http.expectOne('/api/studio/kits/ember-v1');
      practice.finished.emit({ won, score: 100 });
      click('Back to design');
    };
    run('Playtest', true);
    expect(check.disabled).toBe(true);
    run('Test gamelet', false);
    expect(check.disabled).toBe(true);
    run('Test gamelet', true);
    expect(check.disabled).toBe(false);
    expect(check.checked).toBe(false);
    check.click();
    fixture.detectChanges();
    expect(check.checked).toBe(true);
    click('Add hazard');
    expect(check.disabled).toBe(true);
    expect(check.checked).toBe(false);
    click('Undo');
    expect(check.disabled).toBe(true);
  });

  it('never offers a standalone build exposing every level', async () => {
    const game = starter();
    game.levels.pop();
    const { page, find } = await render(game, [], [], { standalonePreviews: true });
    expect(page.textContent).toContain('Keep at least one other level');
    expect(find<HTMLInputElement>('app-gamelet-editor input[type=checkbox]').disabled).toBe(true);
  });

  it('moves a pressure plate and its linked door, navigates by keyboard and saves only the draft', async () => {
    const { cell, paint, click, save, page } = await render();
    expect(page.querySelectorAll('.cell')).toHaveLength(200);
    paint(2, 3);
    click('Move');
    cell(2, 3).dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight' }));
    expect(document.activeElement).toBe(cell(3, 3));
    paint(3, 3);
    paint(14, 8);
    click('Move');
    paint(15, 8);
    const { content } = await save();
    expect(content.levels[0].entities).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ id: 'plate', x: 3, y: 3 }),
        expect.objectContaining({ id: 'door', x: 15, y: 8 }),
      ])
    );
    expect(content.levels[0].rules[0]).toMatchObject({ source: 'plate', door: 'door' });
  });

  it('reopens an unfinished room and flags the unreachable exit until the wall is removed', async () => {
    const project = starter();
    const room = project.levels[0];
    room.tiles = room.tiles.map((row) => row.slice(0, 17) + '#' + row.slice(18));
    const { page, button, click, paint, save } = await render(project);
    expect(page.textContent).toContain('exit is unreachable');
    expect(button('Playtest').disabled).toBe(true);
    click('Erase');
    paint(17, 8);
    expect(button('Playtest').disabled).toBe(false);
    const body = await save();
    expect(body.revision).toBe('d-1');
    expect(body.content.levels[0].tiles[8][17]).toBe('.');
  });

  it('draws a path and keeps challenge references stable when reordering levels', async () => {
    const { click, paint, save, button } = await render(starter());
    expect(button('Delete level').disabled).toBe(true);
    click('Platform');
    paint(5, 6);
    paint(5, 4);
    click('Duplicate');
    click('Earlier');
    const { content } = await save();
    expect(content.levels).toHaveLength(3);
    expect(content.levels[1].id).toBe(content.challenge.level);
    expect(content.levels[0].entities.at(-1)).toMatchObject({
      kind: 'platform',
      x: 5,
      y: 6,
      to: { x: 5, y: 4 },
    });
  });

  it('warns about connected saves and pins the preview to the chosen version', async () => {
    const { page, find, click, http, tick } = await render(starter(), [release]);
    expect(page.textContent).toContain('real saves');
    expect(find<HTMLAnchorElement>('a[href*="preview=true"]').href).toContain(
      '/games/g-1/play?preview=true&release=r-1'
    );
    click('Reopen private source');
    http.expectOne(base + '/releases/r-1/source').flush({ content: starter(), files: [] });
    await tick();
    expect(page.textContent).toContain('Replace the shared draft?');
  });

  it('returns to the draft after a missing play host without uploading or sending a save', async () => {
    const { click, http, tick, page, button } = await render(starter());
    click('Test gamelet');
    await tick();
    http
      .expectOne('/api/studio/kits/lantern-v1')
      .flush(null, { status: 404, statusText: 'Missing' });
    await tick();
    expect(page.querySelector('iframe')).toBeNull();
    click('Back to design');
    expect(button('Playtest').disabled).toBe(false);
    http.expectNone(() => true);
  });

  it.each(['free', 'full', 'standalone'])(
    'binds the %s ZIP to the exact draft and release counter',
    async (mode) => {
      const { click, http, find, fixture, upload, tick, button } = await render(starter(), [], [], {
        paid: mode !== 'free',
      });
      if (mode === 'standalone') {
        click('Test gamelet');
        const practice = fixture.debugElement.query(By.directive(KitPlay)).injector.get(KitPlay);
        http.expectOne('/api/studio/kits/lantern-v1');
        practice.finished.emit({ won: true, score: 100 });
        click('Back to design');
        find<HTMLInputElement>('app-gamelet-editor input[type=checkbox]').click();
        fixture.detectChanges();
      }
      const post = await upload();
      expect(post.request.headers.get('Ayrport-Project-Mode')).toBe(mode);
      expect(post.request.headers.get('If-Ayrport-Draft-Revision')).toBe('d-1');
      expect(post.request.headers.get('If-Ayrport-Release-Revision')).toBe('3');
      expect(post.request.body.type).toBe('application/zip');
      post.flush({ code: 'upload-in-progress' }, { status: 409, statusText: 'Conflict' });
      await tick();
      expect(button('Compare changes')).toBeUndefined();
      expect(button('Save version').disabled).toBe(false);
    }
  );

  it('pauses stale uploads and lets the editor compare before saving against the reviewed version', async () => {
    const { upload, tick, button, reconcile } = await render(starter(), [release]);
    const post = await upload();
    post.flush({ code: 'draft-conflict' }, { status: 409, statusText: 'Conflict' });
    await tick();
    expect(button('Save version').disabled).toBe(true);
    expect(await reconcile()).toEqual(starter());
    expect(button('Save version').disabled).toBe(false);
  });

  it('does not count a release already seen while resolving a draft conflict', async () => {
    const { processing, poll, http, tick, click, save, reconcile } = await render(starter(), [
      release,
    ]);
    await processing();
    const check = await poll();
    click('Duplicate');
    click('Save draft');
    await tick();
    http
      .expectOne({ method: 'PUT', url: base + '/draft' })
      .flush({ code: 'draft-conflict' }, { status: 409, statusText: 'Conflict' });
    await tick();
    expect((await reconcile()).levels).toHaveLength(starter().levels.length + 1);
    check.flush(ready);
    await tick();
    http.expectNone(base + '/draft');
    http.expectOne(base + '/releases').flush([built, release]);
    click('Duplicate');
    expect(await save('4')).toMatchObject({ releaseId: null, revision: 'mine' });
  });

  it('keeps edits in the same project when its build finishes', async () => {
    const { processing, poll, click, tick, http } = await render(starter());
    await processing();
    const check = await poll();
    click('Duplicate');
    check.flush(ready);
    await tick();
    const put = http.expectOne({ method: 'PUT', url: base + '/draft' });
    expect(put.request.headers.get('If-Ayrport-Release-Revision')).toBe('4');
    expect(put.request.body.releaseId).toBe(built.id);
    expect(put.request.body.content.levels).toHaveLength(starter().levels.length + 1);
    put.flush({ revision: 'd-2' });
    await tick();
    http.expectOne(base + '/releases').flush([built]);
  });

  it.each(['starter', 'tune'])(
    'attaches a pending Lantern build only to edits in the same project after accepting %s',
    async (action) => {
      const { processing, poll, http, click, tick, find, save } = await render(starter());
      await processing();
      const check = await poll();
      const url = base + '/draft/suggestions';
      const replacing = action === 'starter';
      click('Game assistance');
      http.expectOne(url).flush({
        enabled: true,
        actions: [action],
        provider: 'Example',
        disclosure: 'Test',
        notice: 'notice',
      });
      await tick();
      const brief = find<HTMLTextAreaElement>('app-game-assist textarea');
      brief.value = replacing ? 'Choose a downhill starter' : 'Jump higher';
      brief.dispatchEvent(new Event('input'));
      await tick();
      click('Send for suggestion');
      await tick();
      const request = http.expectOne({ method: 'POST', url });
      const project = replacing ? downhill() : { ...starter(), jump: 13 };
      request.flush({
        requestId: request.request.body.requestId,
        action,
        kit: project.kit,
        edits: replacing ? [] : [{ field: 'jump', value: 13 }],
      });
      await tick();
      click(replacing ? 'Replace with starter' : 'Apply selected changes');
      await tick();
      const put = http.expectOne({ method: 'PUT', url: base + '/draft' });
      expect(put.request.body.content).toEqual(project);
      put.flush({ revision: 'accepted' });
      await tick();
      check.flush(ready);
      await tick();
      if (replacing) {
        http.expectNone(base + '/draft');
        click('Duplicate');
        expect(await save()).toMatchObject({
          revision: 'accepted',
          releaseId: null,
          content: { kit: 'ember-v1' },
        });
      } else {
        const follow = http.expectOne({ method: 'PUT', url: base + '/draft' });
        expect(follow.request.headers.get('If-Ayrport-Release-Revision')).toBe('4');
        expect(follow.request.body).toMatchObject({
          revision: 'accepted',
          releaseId: built.id,
          content: project,
        });
        follow.flush({ revision: 'built' });
        await tick();
      }
      http.expectOne(base + '/releases').flush([built]);
    }
  );

  it.each(['version', 'import'])(
    'keeps the original base of a replacement from %s when the earlier build finishes',
    async (from) => {
      const { upload, processing, poll, click, tick, http, save, find } = await render(starter(), [
        release,
      ]);
      const post = await upload();
      if (from === 'version') {
        await processing(post);
        click('Reopen private source');
        http.expectOne(base + '/releases/r-1/source').flush({ content: downhill(), files: [] });
      } else {
        const field = find<HTMLInputElement>('input[type=file]');
        const file = new File([JSON.stringify(downhill())], 'import.json');
        Object.defineProperty(field, 'files', { value: [file] });
        field.dispatchEvent(new Event('change'));
      }
      await tick();
      click('Replace shared draft');
      expect(await save()).toMatchObject({
        releaseId: from === 'version' ? release.id : null,
        content: downhill(),
      });
      // A replacement can happen before the upload is even acknowledged.
      if (from === 'import') await processing(post);
      (await poll()).flush(ready);
      await tick();
      http.expectNone(base + '/draft');
      http.expectOne(base + '/releases').flush([built, release]);
    }
  );

  it('does not count a resumed build again after reopening with its new release counter', async () => {
    const { processing, poll, click, tick, http, save } = await render(starter(), [release]);
    await processing();
    click('Discard the draft');
    click('Discard it');
    await tick();
    http.expectOne({ method: 'DELETE', url: base + '/draft?revision=d-1' }).flush(null);
    await tick();
    http.expectOne(base).flush(game);
    http.expectOne(base + '/draft').flush(
      {
        ...saved(starter()),
        files: [],
        revision: 'reopened',
        releaseId: release.id,
        releaseRevision: '4',
      },
      { headers: { 'X-Ayrport-Release-Revision': '4' } }
    );
    await tick();
    http.expectOne(base + '/releases').flush([built, release]);
    await tick();
    (await poll()).flush(ready);
    await tick();
    http.expectNone(base + '/draft');
    http.expectOne(base + '/releases').flush([built, release]);
    click('Duplicate');
    expect(await save('4')).toMatchObject({ releaseId: release.id, revision: 'reopened' });
  });

  it('retains existing draft attachments on edit without moving the bytes', async () => {
    const hashes = ['a'.repeat(64), 'b'.repeat(64)];
    const { click, paint, save } = await render(starter(), [], hashes);
    click('Tile');
    paint(0, 0);
    expect((await save()).files).toEqual(hashes);
  });

  it('retains attachments from the latest private source on first save', async () => {
    const files = ['a'.repeat(64)];
    const { http, tick, save } = await render(undefined, [release]);
    http.expectOne(base + '/releases/r-1/source').flush({ content: starter(), files });
    await tick();
    expect(await save()).toMatchObject({ releaseId: 'r-1', files });
  });

  it('disposes of play and refuses pending exports permanently when the same workspace revokes edit access', async () => {
    const { click, http, tick, page } = await render(starter());
    const role = (role: 'Owner' | 'Viewer') =>
      TestBed.inject(WorkspaceService).setWorkspaces([
        testWorkspace({ id: 'ws_1', slug: 'mine', role }),
      ]);
    const download = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);
    click('Test gamelet');
    await tick();
    const host = http.expectOne('/api/studio/kits/lantern-v1');
    expect(page.querySelector('iframe')).not.toBeNull();
    click('Export private source');
    role('Viewer');
    await tick();
    expect(host.cancelled).toBe(true);
    expect(page.querySelector('iframe')).toBeNull();
    expect(page.textContent).toContain('Your access changed');
    role('Owner');
    await tick();
    expect(page.textContent).not.toContain('Export private source');
    expect(page.querySelector('.board')).toBeNull();
    expect(download).not.toHaveBeenCalled();
    http.expectNone(() => true);
  });

  it('rejects a foreign project without silently replacing it with the starter', async () => {
    const { page } = await render({ ...starter(), kit: 'foreign' } as unknown as LanternProject);
    expect(page.querySelector('.board')).toBeNull();
    expect(page.textContent).toContain('kept unchanged');
  });
});
