import { readFileSync } from 'node:fs';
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
import { starter, type LanternProject } from './lantern';

const base = '/api/workspaces/ws_1/games/g-1';
const game = { id: 'g-1', kind: 'game', title: 'My game', activeReleaseId: 'other' };
const release = { id: 'r-1', createdAt: '2026-02-02T10:00:00Z', version: '1' };
const saved = (content: LanternProject) => ({
  content,
  revision: 'd-1',
  releaseId: null,
  releaseRevision: '3',
});

async function render(
  content?: LanternProject,
  versions: (typeof release)[] = [],
  files: string[] = []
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
        useValue: { snapshot: { paramMap: convertToParamMap({ gameId: 'g-1' }) } },
      },
    ],
  });
  const fixture = TestBed.createComponent(DesignPage);
  const page = fixture.nativeElement as HTMLElement;
  const http = TestBed.inject(HttpTestingController);
  const tick = async () => {
    await new Promise((done) => setTimeout(done));
    fixture.detectChanges();
  };
  fixture.detectChanges();
  http.expectOne(base).flush(game);
  http
    .expectOne(base + '/draft')
    .flush(content ? { ...saved(content), files } : null, {
      headers: { 'X-Ayrport-Release-Revision': '3' },
    });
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
  const save = async () => {
    click('Save draft');
    await tick();
    const request = http.expectOne({ method: 'PUT', url: base + '/draft' });
    expect(request.request.headers.get('If-Ayrport-Release-Revision')).toBe('3');
    const body = request.request.body;
    request.flush({ revision: 'd-2' });
    await tick();
    return body;
  };
  return { page, fixture, http, tick, find, button, click, cell, paint, save };
}

describe('Game design', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    sessionStorage.clear();
    vi.restoreAllMocks();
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

  it('uploads the compiled ZIP against the exact draft, release counter and gamelet mode', async () => {
    const { click, http } = await render(starter());
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) => {
      const path = String(url);
      if (!/^\/(studio-kit\/v1|sdk)\/[a-zA-Z0-9.-]+$/.test(path)) throw new Error(path);
      return new Response(readFileSync('public' + path, 'utf8'));
    });
    click('Save version');
    const post = await vi.waitFor(
      () => http.expectOne({ method: 'POST', url: base + '/uploads' }),
      { timeout: 3000 }
    );
    expect(post.request.headers.get('Ayrport-Project-Mode')).toBe('free');
    expect(post.request.headers.get('If-Ayrport-Draft-Revision')).toBe('d-1');
    expect(post.request.headers.get('If-Ayrport-Release-Revision')).toBe('3');
    expect(post.request.body.type).toBe('application/zip');
    post.flush(null, { status: 409, statusText: 'Conflict' });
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
