import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { provideTestInstance, type TestInstance } from '@/core/instance.testing';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { ToastService, UnsavedChanges } from '@jagveerllc/platform/ui';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import type { Workspace } from '@/api/types';
import { StudioPage } from './studio.page';

const unsaved = () => TestBed.inject(UnsavedChanges).any();

const game = {
  kind: 'game',
  id: 'g-1',
  slug: 'space-rocks',
  title: 'Space Rocks',
  description: 'Mind the rocks.',
  audience: 'Private',
  isPublished: false,
  isHidden: false,
  hasValidatedRelease: false,
};
const usage = {
  games: 1,
  publishedGames: 0,
  offlineGames: 0,
  retainedBytes: 0,
  deliveredBytesThisMonth: 0,
  limits: { games: 5 },
  paidThrough: null,
  hidden: false,
};

const page = (items: unknown[]) => ({ items, nextCursor: null, total: items.length });

/** The one request for titles that is waiting. */
const titles = (http: HttpTestingController) =>
  http.expectOne(({ method, url }) => method === 'GET' && url === '/api/workspaces/ws_1/games');

async function render(workspace: Partial<Workspace> = {}, config: TestInstance = {}) {
  TestBed.configureTestingModule({
    imports: [StudioPage],
    providers: [
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideTestInstance(config),
      provideStubAuth(new StubAuthProvider().signIn()),
      provideTestWorkspaces([testWorkspace({ id: 'ws_1', ...workspace })]),
    ],
  });
  const fixture = TestBed.createComponent(StudioPage);
  fixture.detectChanges();
  const http = TestBed.inject(HttpTestingController);
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
  };
  return { fixture, http, settle, element: fixture.nativeElement as HTMLElement };
}

describe('StudioPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it("lists the current workspace's games, linked under its slug, and its usage", async () => {
    const { http, settle, element } = await render();
    titles(http).flush(page([game, { ...game, id: 'g-2', title: 'Paused', isHidden: true }]));
    http.expectOne('/api/workspaces/ws_1/usage').flush(usage);
    await settle();

    element.querySelector<HTMLButtonElement>('[aria-controls="new-game"]')!.click();
    expect(document.activeElement).toBe(element.querySelector('#game-title'));
    expect(element.querySelector<HTMLInputElement>('#game-title')!.maxLength).toBe(200);
    expect(element.textContent).toContain('Arcade');
    expect(element.textContent).toContain('Hidden');
    expect(element.querySelector('a[href="/w/arcade/games/g-1"]')?.textContent).toContain(
      'Manage game'
    );
    expect(element.textContent).toContain('1 of 5 used');
    expect(element.querySelector('[data-testid="cannot-publish"]')).toBeNull();
  });

  it('puts the downloads for building beside the titles, below the new draft', async () => {
    const { http, settle, element } = await render();
    titles(http).flush(page([game]));
    http.expectOne('/api/workspaces/ws_1/usage').flush(usage);
    await settle();
    const tools = element.querySelector('app-creator-tools')!;
    expect(tools.previousElementSibling!.tagName).toBe('APP-STUDIO-DRAFT');
    expect(tools.parentElement!.previousElementSibling!.tagName).toBe('APP-STUDIO-TITLES');
  });

  it('knows a draft that would be lost by leaving', async () => {
    const { fixture, http, settle, element } = await render();
    titles(http).flush(page([]));
    http.expectOne('/api/workspaces/ws_1/usage').flush(usage);
    await settle();
    expect(unsaved()).toBe(false);
    const title = element.querySelector<HTMLInputElement>('#game-title')!;
    title.value = 'A work in progress';
    title.dispatchEvent(new Event('input'));
    await settle();
    const unload = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(unload);
    expect(unload.defaultPrevented).toBe(true);
    expect(unsaved()).toBe(true);
    expect(title.value).toBe('A work in progress');
  });

  it("explains a workspace that can't publish, with the configured upgrade link", async () => {
    const { http, settle, element } = await render({ canPublish: false });
    titles(http).flush(page([]));
    http.expectOne('/api/workspaces/ws_1/usage').flush(usage);
    await settle();

    const card = element.querySelector('[data-testid="cannot-publish"]')!;
    expect(card.textContent).toContain("plan doesn't include publishing.");
    expect(card.querySelectorAll('a, button')).toHaveLength(1);
    expect(element.querySelector('[data-testid="usage"]')).toBeNull();
    const upgrade = new URL(card.querySelector('a[href^="https://"]')!.getAttribute('href')!);
    expect(upgrade.searchParams.get('product')).toBe('ayrport');
    expect(upgrade.searchParams.get('workspace')).toBe('ws_1');
    expect(element.querySelector('#game-title')).toBeNull();
    expect(element.textContent).not.toMatch(/\bPro\b|subscription|price/);
  });

  it('says that a moderator hid everything the workspace makes public', async () => {
    const { http, settle, element } = await render({ kind: 'Personal' });
    titles(http).flush(page([game]));
    http.expectOne('/api/workspaces/ws_1/usage').flush({ ...usage, hidden: true });
    await settle();
    expect(element.querySelector('app-hidden-notice')!.textContent).toMatch(
      /Hidden by a moderator\. .*nothing new can go\s+public\. .*named people\s+still open\./s
    );
  });

  it("shows a Viewer neither the workspace's drafts nor the new-draft form", async () => {
    const { http, settle, element } = await render({ role: 'Viewer', canPublish: false });
    http.expectNone('/api/workspaces/ws_1/usage');
    await settle();

    http.expectNone((request) => request.url === '/api/workspaces/ws_1/games');
    expect(element.textContent).not.toContain('Your titles');
    expect(element.querySelector('a[href="/games"]')?.textContent).toContain('Games');
    expect(element.querySelector('[data-testid="cannot-publish"]')).toBeNull();
    expect(element.querySelector('#game-title')).toBeNull();
  });

  it('locks all draft fields during creation and keeps the values on a failed request', async () => {
    const { http, settle, element } = await render();
    titles(http).flush(page([]));
    http.expectOne('/api/workspaces/ws_1/usage').flush(usage);
    await settle();

    const fields = [
      ...element.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>(
        '#new-game input, #new-game textarea'
      ),
    ];
    const values = ['Test flight'];
    expect(fields).toHaveLength(values.length);
    fields.forEach((field, index) => {
      field.value = values[index];
      field.dispatchEvent(new Event('input'));
    });
    await settle();
    const submit = element.querySelector<HTMLButtonElement>('#new-game button[type="submit"]')!;
    submit.click();
    await settle();

    const request = http.expectOne({ method: 'POST', url: '/api/workspaces/ws_1/games' });
    expect(fields.every((field) => field.disabled)).toBe(true);
    expect(submit.disabled).toBe(true);
    request.flush(
      { code: 'games-limit', detail: 'Your plan has room for 2 titles.' },
      { status: 409, statusText: 'Conflict' }
    );
    await settle();
    expect(fields.every((field) => !field.disabled)).toBe(true);
    expect(fields.map((field) => field.value)).toEqual(values);
    expect(submit.disabled).toBe(false);
    expect(element.textContent).toContain('Your plan has room for 2 titles.');
  });

  it('opens the draft it created', async () => {
    const { fixture, http, settle, element } = await render();
    titles(http).flush(page([]));
    http.expectOne('/api/workspaces/ws_1/usage').flush(usage);
    await settle();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    const title = element.querySelector<HTMLInputElement>('#game-title')!;
    title.value = 'Space Rocks';
    title.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('form button[type="submit"]')!.click();
    await settle();

    const request = http.expectOne({ method: 'POST', url: '/api/workspaces/ws_1/games' });
    expect(request.request.body).toEqual({ kind: 'game', title: 'Space Rocks' });
    request.flush(game);
    await settle();

    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'g-1']);
    expect(unsaved()).toBe(false);
  });

  it('puts back in one step what went offline with the plan', async () => {
    const { http, settle, element } = await render();
    const toast = vi.spyOn(TestBed.inject(ToastService), 'success');
    const offline = { ...game, audience: 'Public', hasValidatedRelease: true, canReturn: true };
    const load = (shown: unknown[], published: number, waiting = 0) => {
      titles(http).flush(page(shown));
      http.expectOne('/api/workspaces/ws_1/usage').flush({
        ...usage,
        publishedGames: published,
        offlineGames: waiting,
        limits: { published_games: 3 },
      });
      return settle();
    };
    await load([offline, { ...offline, id: 'g-2' }, { ...game, id: 'g-3' }], 1, 2);
    const notice = () => element.querySelector('[data-testid="titles-to-return"]');
    expect(notice()!.textContent).toContain('2 titles went offline when the plan ended.');
    expect(element.textContent).toContain('Offline');
    notice()!.querySelector('button')!.click();
    http
      .expectOne({ method: 'POST', url: '/api/workspaces/ws_1/games/return' })
      .flush({ restored: 2, offline: 0 });
    await settle();
    expect(toast).toHaveBeenCalledWith('Your titles are live again.');
    await load([{ ...game, isPublished: true }], 3);
    expect(notice()).toBeNull();
  });

  it('warns before the downloads of the month run out', async () => {
    const { http, settle, element } = await render();
    titles(http).flush(page([game]));
    http.expectOne('/api/workspaces/ws_1/usage').flush({
      ...usage,
      deliveredBytesThisMonth: 22 * 1024 * 1048576,
      limits: { monthly_delivery_mb: 25 * 1024 },
    });
    await settle();
    expect(element.querySelector('[data-testid="limit-notice"]')!.textContent).toContain(
      'This workspace has used 22 GiB of 25 GiB of downloads.'
    );
    expect(element.querySelector('[data-testid="usage"]')!.textContent).toMatch(
      /other people can play again on the first\s+of next month/
    );
  });

  it('says so when the plan has no room for everything', async () => {
    const { http, settle, element } = await render();
    titles(http).flush(page([1, 2, 3].map((id) => ({ ...game, id: `g-${id}`, canReturn: true }))));
    http.expectOne('/api/workspaces/ws_1/usage').flush({
      ...usage,
      games: 3,
      offlineGames: 3,
      retainedBytes: 400 * 1048576,
      limits: { games: 2, published_games: 2, retained_bytes_mb: 300 },
    });
    await settle();
    const notice = element.querySelector('[data-testid="titles-to-return"]')!;
    expect(notice.textContent).toContain('Your plan has room for 2 live titles.');
    expect(notice.querySelector('button')).toBeNull();
    expect(notice.querySelector('a')!.getAttribute('href')).toBe('/?state=Offline');
    expect(element.querySelector('[data-testid="over-plan"]')!.textContent).toMatch(
      /Everything stays.*Delete old versions.*or change the plan\./s
    );
  });

  it('offers stories only when enabled, and creates one from its name', async () => {
    const { http, element, settle } = await render({}, { kinds: ['game', 'story'] });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    titles(http).flush(page([]));
    http.expectOne('/api/workspaces/ws_1/usage').flush(usage);
    await settle();
    const buttons = [...element.querySelectorAll<HTMLButtonElement>('#new-game button')];
    buttons.find((button) => button.textContent.trim() === 'story')!.click();
    await settle();
    const title = element.querySelector<HTMLInputElement>('#game-title')!;
    title.value = 'The Ice Garden';
    title.dispatchEvent(new Event('input'));
    await settle();
    expect(element.querySelectorAll('#new-game input, #new-game textarea')).toHaveLength(1);
    element.querySelector<HTMLButtonElement>('#new-game button[type=submit]')!.click();
    const request = http.expectOne({ method: 'POST', url: '/api/workspaces/ws_1/games' });
    expect(request.request.body).toEqual({ kind: 'story', title: 'The Ice Garden' });
    request.flush({ ...game, ...request.request.body });
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'g-1']);
  });
});
