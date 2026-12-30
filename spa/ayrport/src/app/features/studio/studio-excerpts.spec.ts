import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, describe, expect, it } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { StudioExcerptsComponent } from './studio-excerpts';

const base = '/api/workspaces/ws/stories/book/excerpts';
const makeSlot = (slug: string) => ({
  id: slug,
  slug,
  gameId: 'book',
  stateToken: 'state-' + slug,
  activeRevisionId: null as string | null,
  revisions: [{ id: 'draft-' + slug, entry: 'excerpt', title: slug, available: true }],
});
const list = {
  releaseId: 'active',
  limit: 20,
  items: [makeSlot('signal'), makeSlot('window')],
  declarations: ['signal', 'window'].map((slug) => ({
    slug,
    title: slug,
    durationSeconds: 15,
    routeId: 'doorstep',
    suitability: 'general',
  })),
};
describe('StudioExcerptsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());
  async function render(data = list, isPublic = true, mature = false) {
    TestBed.configureTestingModule({
      imports: [StudioExcerptsComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideStubAuth(new StubAuthProvider().signIn()),
        provideTestInstance({ kinds: ['game', 'story'], storyExcerpts: true }),
      ],
    });
    const fixture = TestBed.createComponent(StudioExcerptsComponent);
    for (const [key, value] of Object.entries({
      workspace: 'ws',
      workspaceSlug: 'my-studio',
      storyId: 'book',
      release: 'active',
      canEdit: true,
      parentToken: 'v1',
      isPublic,
      mature,
    }))
      fixture.componentRef.setInput(key, value);
    const http = TestBed.inject(HttpTestingController);
    const root = fixture.nativeElement as HTMLElement;
    const sync = async () => {
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
    };
    const button = (text: string) =>
      [...root.querySelectorAll('button')].find((b) => b.textContent.trim() === text);
    const confirm = async (text: string) => {
      button(text)!.click();
      fixture.detectChanges();
      root.querySelector<HTMLButtonElement>('[data-testid=confirm]')!.click();
      await sync();
    };
    fixture.detectChanges();
    http.expectOne(base).flush(data);
    await sync();
    return { fixture, http, root, sync, button, confirm };
  }

  it('creates review drafts only from the active declaration and hides publication when private', async () => {
    const { root, button, confirm, http, sync } = await render({ ...list, items: [] }, false);
    expect(root.textContent).toContain('2 declared excerpts need a draft');
    await confirm('Create draft');
    const request = http.expectOne({ url: base, method: 'POST' });
    expect(request.request.body).toEqual({ entry: 'excerpt', releaseId: 'active', slug: 'signal' });
    request.flush(list.items[0]);
    await sync();
    http.expectOne(base).flush(list);
    await sync();
    expect(button('Publish excerpt')).toBeUndefined();
    expect(button('Preview excerpt')).toBeTruthy();
    button('Preview excerpt')!.click();
    await sync();
    const launch = http.expectOne('/api/stories/book/excerpts/signal/launch');
    expect(launch.request.body).toMatchObject({ revisionId: 'draft-signal', preview: true });
    const link = root.querySelector<HTMLAnchorElement>('a[href^="/stories/book/read"]')!;
    expect(Object.fromEntries(new URL(link.href).searchParams)).toEqual({
      release: 'active',
      excerpt: 'signal',
      revision: 'draft-signal',
      preview: 'true',
      workspace: 'my-studio',
    });
    root.querySelector<HTMLButtonElement>('[aria-label="Close"]')!.click();
    await sync();
    expect(launch.cancelled).toBe(true);
  });

  it('preserves per-item publication results and retries only an unchanged failed revision', async () => {
    const { root, http, sync, confirm } = await render();
    for (const check of root.querySelectorAll<HTMLInputElement>('[type=checkbox]')) check.click();
    await sync();
    await confirm('Publish selected (2)');
    const first = http.expectOne(base + '/signal/publication');
    expect(first.request.body).toEqual({ stateToken: 'state-signal', revisionId: 'draft-signal' });
    const published = { ...list.items[0], activeRevisionId: 'draft-signal' };
    first.flush(published);
    await sync();
    http
      .expectOne(base + '/window/publication')
      .flush({}, { status: 429, statusText: 'Slow down' });
    await sync();
    http.expectOne(base).flush({ ...list, items: [published, list.items[1]] });
    await sync();
    expect(root.textContent).toContain('signal · Published');
    expect(root.textContent).toContain('Wait a moment and try again');
    expect(root.querySelectorAll('[type=checkbox]:checked').length).toBe(1);
    await confirm('Publish excerpt');
    const retry = http.expectOne(base + '/window/publication');
    expect(retry.request.body).toEqual({ stateToken: 'state-window', revisionId: 'draft-window' });
    retry.flush({}, { status: 409, statusText: 'Changed' });
    await sync();
    http
      .expectOne(base)
      .flush({ ...list, items: [published, { ...list.items[1], stateToken: 'new' }] });
    await sync();
    expect(root.querySelectorAll('[type=checkbox]:checked').length).toBe(0);
    await confirm('Withdraw');
    const withdrawal = http.expectOne(base + '/signal/publication');
    expect(withdrawal.request.body).toEqual({ stateToken: 'state-signal', revisionId: null });
    withdrawal.flush(list.items[0]);
    await sync();
    http.expectOne(base).flush(list);
    await sync();
  });

  it('requires an explicit review of each revision before single publication', async () => {
    const { button, root, http, sync, confirm } = await render();
    expect(button('Publish excerpt')!.disabled).toBe(true);
    button('Publish excerpt')!.click();
    await sync();
    expect(root.querySelector('app-confirm-dialog')).toBeNull();
    root.querySelector<HTMLInputElement>('[type=checkbox]')!.click();
    await sync();
    expect(button('Publish excerpt')!.disabled).toBe(false);
    await confirm('Publish excerpt');
    const approval = http.expectOne(base + '/signal/publication');
    expect(approval.request.body).toEqual({
      stateToken: 'state-signal',
      revisionId: 'draft-signal',
    });
    approval.flush(list.items[0]);
    await sync();
    http.expectOne(base).flush(list);
    await sync();
    expect(button('Publish excerpt')!.disabled).toBe(true);
  });

  it('explains reserved slugs and omits draft creation for retired excerpts', async () => {
    const data = { ...list, items: [], retiredSlugs: ['signal', 'window'] };
    const { root, button } = await render(data);
    expect(root.textContent).toContain('This slug was retired.');
    expect(button('Create draft')).toBeUndefined();
    expect(root.textContent).not.toContain('need a draft');
  });

  it('never treats a stale excerpt as live', async () => {
    const stale = makeSlot('signal');
    stale.activeRevisionId = 'draft-signal';
    stale.revisions[0].available = false;
    const { root, button } = await render({ ...list, items: [stale] });
    expect(button('Review new version')).toBeTruthy();
    expect(button('Publish excerpt')).toBeUndefined();
    expect(root.querySelector('dl')?.textContent).toMatch(/Live\s*0/);
  });

  it('publishes an excerpt with mature themes only from a story that says it has them', async () => {
    const [signal] = list.declarations;
    const mature = {
      ...list,
      items: [makeSlot('signal')],
      declarations: [{ ...signal, suitability: 'mature' }],
    };
    const { root } = await render(mature);
    expect(root.textContent).toContain('Give the story the same content label first.');
    TestBed.resetTestingModule();
    const { root: same } = await render(mature, true, true);
    expect(same.textContent).not.toContain('content label first');
  });
});
