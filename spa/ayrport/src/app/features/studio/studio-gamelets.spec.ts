import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { provideTestApp } from '@jagveerllc/platform/testing';
import { StudioGameletsComponent } from './studio-gamelets';

const base = '/api/workspaces/ws/games/space';
const list = base + '/gamelets';
const revision = {
  id: 'draft',
  entry: 'project',
  available: true,
  title: 'First Flight',
  objective: 'Fly through the rings',
  durationSeconds: 30,
  achievementId: 'pilot',
  sha256: 'c'.repeat(64),
  createdAt: '2026-12-19T09:00:00Z',
};
const active = { ...revision, id: 'published', title: 'Past Flight', achievementId: null };
const item = {
  gameId: 'space',
  id: 'flight',
  slug: 'first-flight',
  stateToken: 'initial',
  activeRevisionId: active.id as string | null,
  revisions: [revision, active],
};
const declarations = [
  {
    slug: 'first-flight',
    title: 'First Flight',
    objective: 'Fly through the rings',
    durationSeconds: 30,
    achievementId: 'pilot',
  },
  {
    slug: 'second-flight',
    title: 'Second Flight',
    objective: 'Survive 40 seconds',
    durationSeconds: 40,
    achievementId: null,
  },
];
const release = { releaseId: 'validated-release', declarations };

describe('StudioGameletsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(items: (typeof item)[] = [item], isPublic = true, config = release) {
    TestBed.configureTestingModule({
      imports: [StudioGameletsComponent],
      providers: [provideTestApp()],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(StudioGameletsComponent);
    const page = fixture.nativeElement as HTMLElement;
    fixture.componentRef.setInput('base', base);
    fixture.componentRef.setInput('canEdit', true);
    fixture.componentRef.setInput('hasBuild', true);
    fixture.componentRef.setInput('isPublic', isPublic);
    fixture.componentRef.setInput('achievements', [{ id: 'pilot', name: 'Ace pilot' }]);
    const sync = async () => {
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
    };
    const button = (name: string) =>
      Array.from(page.querySelectorAll('button')).find((b) => b.textContent.trim() === name)!;
    const confirm = () => page.querySelector<HTMLButtonElement>('[data-testid="confirm"]')!.click();
    const change = (id: string, value: string) => {
      const element = page.querySelector<HTMLInputElement | HTMLSelectElement>('#gamelet-' + id)!;
      element.value = value;
      element.dispatchEvent(new Event(element.tagName === 'SELECT' ? 'change' : 'input'));
    };
    fixture.detectChanges();
    http.expectOne({ method: 'GET', url: list }).flush({ limit: 20, items, ...config });
    await sync();
    return { fixture, page, button, http, confirm, change, sync };
  }

  it('only offers unused release declarations, never uploads code or accepts custom metadata', async () => {
    const { page, button, http, sync } = await render();
    expect(page.textContent).toContain('2 previews in it');
    button('New preview').click();
    await sync();
    expect(page.querySelector('#gamelet-entry')?.textContent).toContain('Second Flight');
    expect(page.querySelector('#gamelet-entry')?.textContent).not.toContain('First Flight');
    expect(page.querySelector('input[type="file"], #gamelet-slug, #gamelet-title')).toBeNull();
    button('Save draft').click();
    const create = http.expectOne({ method: 'POST', url: list });
    expect(create.request.body).toEqual({
      slug: 'second-flight',
      entry: 'project',
      releaseId: 'validated-release',
    });
    create.flush(
      { code: 'gamelet-conflict', detail: 'This gamelet changed. Refresh the list.' },
      { status: 409, statusText: 'Conflict' }
    );
    await sync();
    expect(page.querySelector('[role=alert]')?.textContent).toContain('Refresh the list');
    expect(page.querySelector('#gamelet-entry')).toBeTruthy();
  });

  it('explains releases without gamelets and blocks publication of stale revisions', async () => {
    const stale = { ...item, revisions: [{ ...revision, available: false }, active] };
    const { page, button } = await render([stale], true, { ...release, declarations: [] });
    expect(page.textContent).toContain('ayrport-game.json');
    expect(page.textContent).toContain('no longer matches');
    for (const name of ['New preview', 'New revision', 'Preview', 'Publish revision'])
      expect(button(name).disabled).toBe(true);
  });

  it('adds a revision to a full title’s slot whose entry no longer matches the current version, and keeps the old one', async () => {
    const full = Array.from({ length: 20 }, (_, i) => ({
      ...item,
      id: 'gamelet-' + i,
      slug: i === 18 ? 'first-flight' : 'slot-' + i,
      revisions: [{ ...active, available: false }],
    }));
    const { page, button, http, change, sync } = await render(full);
    expect(button('New preview').disabled).toBe(true);
    change('selection', 'gamelet-18');
    await sync();
    expect(page.textContent).toContain('no longer matches the current version of the title');
    expect(button('Preview').disabled).toBe(true);
    button('New revision').click();
    await sync();
    expect(page.querySelector('#gamelet-entry')).toBeNull();
    expect(page.querySelector('[role=dialog]')?.textContent).toContain('first-flight');
    button('Save draft').click();
    const request = http.expectOne({ method: 'POST', url: list + '/gamelet-18/revisions' });
    expect(request.request.body).toEqual({
      stateToken: 'initial',
      entry: 'project',
      releaseId: 'validated-release',
    });
    request.flush({
      ...full[18],
      stateToken: 'updated',
      revisions: [revision, ...full[18].revisions],
    });
    await sync();
    expect(page.querySelector('article')?.textContent).toContain('First Flight');
    expect(page.querySelector('article')?.textContent).toContain('Past Flight');
    expect(button('Preview').disabled).toBe(false);
    expect(button('New preview').disabled).toBe(true);
  });

  it('launches the exact revision only on demand as a private preview and disposes it on close', async () => {
    const { page, button, http, sync } = await render([item], false);
    expect(button('Publish revision').disabled).toBe(true);
    button('Preview').click();
    await sync();
    const launch = http.expectOne({
      method: 'POST',
      url: '/api/games/space/gamelets/flight/launch',
    });
    expect(launch.request.body).toEqual({ revisionId: 'draft', preview: true });
    const frame = page.querySelector('iframe')!;
    expect(frame.getAttribute('sandbox')).toBe('allow-scripts allow-same-origin');
    expect(frame.hasAttribute('srcdoc')).toBe(false);
    page.querySelector<HTMLButtonElement>('[role="dialog"] button')!.click();
    await sync();
    expect(page.querySelector('iframe')).toBeNull();
    expect(launch.cancelled).toBe(true);
  });

  it('confirms each exact publication, rollback, disable and retirement with its latest state token', async () => {
    const { page, button, http, confirm, change, sync } = await render();
    const publication = list + '/flight/publication';
    button('Publish revision').click();
    await sync();
    http.expectNone(publication);
    confirm();
    const enable = http.expectOne({ method: 'PUT', url: publication });
    expect(enable.request.body).toEqual({ revisionId: 'draft', stateToken: 'initial' });
    enable.flush({ ...item, stateToken: 'second', activeRevisionId: 'draft' });
    await sync();
    expect(page.querySelector('a')?.getAttribute('href')).toContain(
      '/explore?game=space&gamelet=flight'
    );
    change('revision', 'published');
    await sync();
    button('Publish revision').click();
    await sync();
    confirm();
    const rollback = http.expectOne({ method: 'PUT', url: publication });
    expect(rollback.request.body).toEqual({ revisionId: 'published', stateToken: 'second' });
    rollback.flush({ ...item, stateToken: 'third' });
    await sync();
    button('Disable preview').click();
    await sync();
    confirm();
    const disable = http.expectOne({ method: 'PUT', url: publication });
    expect(disable.request.body).toEqual({ revisionId: null, stateToken: 'third' });
    disable.flush({ ...item, stateToken: 'fourth', activeRevisionId: null });
    await sync();
    button('Delete preview').click();
    await sync();
    confirm();
    http
      .expectOne({ method: 'DELETE', url: list + '/flight?stateToken=fourth' })
      .flush(null, { status: 204, statusText: 'No Content' });
    await sync();
    expect(page.textContent).toContain('0 of 20 slots used');
    expect(page.querySelector('article')).toBeNull();
  });

  it('never silently retries stale state or offers a public action after access changes', async () => {
    const { fixture, page, button, http, confirm, sync } = await render();
    button('Publish revision').click();
    await sync();
    confirm();
    http
      .expectOne({ method: 'PUT', url: list + '/flight/publication' })
      .flush(
        { code: 'gamelet-conflict', detail: 'This gamelet changed. Refresh the list.' },
        { status: 409, statusText: 'Conflict' }
      );
    await sync();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('Refresh the list');
    button('Refresh').click();
    http
      .expectOne(list)
      .flush({ limit: 20, items: [{ ...item, stateToken: 'changed', activeRevisionId: 'draft' }] });
    fixture.componentRef.setInput('canEdit', false);
    await sync();
    expect(button('New preview')).toBeUndefined();
    expect(button('Delete preview')).toBeUndefined();
    expect(button('Publish revision')).toBeUndefined();
    expect(button('Preview')).toBeUndefined();
  });
});
