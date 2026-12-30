import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { StubAuthProvider, provideStubAuth } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { RemixesPage } from './remixes.page';

const offer = {
  grantId: 'a',
  releaseId: 'r1',
  kind: 'game',
  sourceGameId: 'origin',
  title: 'Harbor lights',
  credit: 'Arcade',
  components: ['Rooms', 'Kit art'],
  terms: 'Free on this site',
  termsVersion: '1',
  digest: '123',
};

const firstPage = [
  offer,
  { ...offer, grantId: null, title: 'Offline' },
  { ...offer, kind: 'story', title: 'Unsupported' },
];

async function render(items = firstPage, cursor?: string) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideStubAuth(new StubAuthProvider().signIn()),
      provideTestInstance({ remixesEnabled: true, projectsEnabled: true, kinds: ['game', 'poem'] }),
      provideTestWorkspaces(),
    ],
  });
  const fixture = TestBed.createComponent(RemixesPage);
  const page = fixture.nativeElement as HTMLElement;
  const http = TestBed.inject(HttpTestingController);
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const tick = async () => {
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
  };
  const button = (label: string) =>
    [...page.querySelectorAll('button')].find((b) => b.textContent.includes(label))!;
  const click = async (label: string) => {
    button(label).click();
    await tick();
  };
  const destination = async () => {
    const select = page.querySelector('select')!;
    select.value = 'ws-1';
    select.dispatchEvent(new Event('change'));
    await tick();
  };
  fixture.detectChanges();
  http.expectOne('/api/remixes').flush(items, {
    headers: cursor ? { 'X-Ayrport-Next-Cursor': cursor } : {},
  });
  await tick();
  return { page, http, navigate, button, click, tick, destination };
}

describe('Explore starter gallery', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('lets readers continue past an empty page and retry without losing earlier offers', async () => {
    const { page, http, click, button, tick } = await render([], 'older');
    expect(page.textContent).not.toContain('No community offers');
    http.expectNone('/api/remixes?cursor=older');
    await click('Load more');
    http.expectOne('/api/remixes?cursor=older').flush(firstPage, {
      headers: { 'X-Ayrport-Next-Cursor': 'last' },
    });
    await tick();
    expect(page.textContent).not.toMatch(/Offline|Unsupported/);
    await click('Load more');
    http.expectOne('/api/remixes?cursor=last').flush(null, { status: 503, statusText: 'Busy' });
    await tick();
    expect(button('Harbor lights')).toBeDefined();
    await click('Try again');
    http
      .expectOne('/api/remixes?cursor=last')
      .flush([offer, { ...offer, grantId: 'b', title: 'River' }]);
    await tick();
    expect(page.textContent?.match(/Harbor lights/g)).toHaveLength(1);
    expect(button('River')).toBeDefined();
    expect(button('Load more')).toBeUndefined();
  });

  it('checks a community offer again and refreshes when a release is withdrawn', async () => {
    const { page, http, click, tick } = await render();
    expect(page.textContent).not.toMatch(/Offline|Unsupported/);
    await click('Harbor lights');
    http.expectOne('/api/remixes/a').flush(null, { status: 404, statusText: 'Gone' });
    await tick();
    http.expectOne('/api/remixes').flush([]);
    await tick();
    expect(page.textContent).toContain('This offer is unavailable');
    expect(page.querySelector('select')).toBeNull();
    http.expectNone((request) => request.method === 'POST');
  });

  it('uses the fresh game manifest and requires editing access through creation', async () => {
    const { page, http, click, tick, destination, navigate, button } = await render();
    await click('Harbor lights');
    http.expectOne('/api/remixes/a').flush({ ...offer, digest: 'fresh' });
    await tick();
    await destination();
    page.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click();
    await tick();
    const ws = TestBed.inject(WorkspaceService);
    ws.setWorkspaces([testWorkspace({ role: 'Viewer', canPublish: false })]);
    await tick();
    expect(button('Create private draft')).toBeUndefined();
    expect(page.textContent).toContain('You need a workspace');
    http.expectNone((request) => request.method === 'POST');
    ws.setWorkspaces([testWorkspace()]);
    await tick();
    await destination();
    const acceptance = page.querySelector<HTMLInputElement>('input[type="checkbox"]')!;
    expect(acceptance.checked).toBe(false);
    acceptance.click();
    await tick();
    await click('Create private draft');
    const post = http.expectOne({ method: 'POST', url: '/api/workspaces/ws-1/remixes' });
    expect(post.request.body).toMatchObject({ grantId: 'a', digest: 'fresh', accepted: true });
    post.flush({ id: 'g-1', kind: 'game', slug: 'lights' });
    await tick();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'g-1', 'design']);
  });

  it('creates licensed starter text through ordinary Studio creation, without a community grant', async () => {
    const { http, click, tick, destination, navigate, page } = await render();
    await click('Paper Boats');
    expect(page.textContent).toContain('Apache-2.0');
    expect(page.textContent).toContain('the names of ports');
    await destination();
    await click('Create private draft');
    const post = http.expectOne({ method: 'POST', url: '/api/workspaces/ws-1/games' });
    expect(post.request.body.initialDraft.edition.text).toContain('grocery list');
    expect(post.request.headers.get('Idempotency-Key')).toBeTruthy();
    post.flush({ id: 'p-1' });
    await tick();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'p-1']);
  });
});
