import { vi } from 'vitest';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { provideTestWorkspaces } from '@/core/workspaces/workspace.testing';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { UnsavedChanges } from '@jagveerllc/platform/ui';
import { NativeStudioPage } from './native-studio.page';
import { StudioPage } from './studio.page';

const unsaved = () => TestBed.inject(UnsavedChanges).any();

const draft = {
  id: 'p-1',
  slug: 'tide',
  title: 'Tide',
  description: 'A poem',
  supportUrl: '',
  kind: 'poem',
  isPublished: false,
  audience: 'Private',
  isHidden: false,
  stateToken: 'v1',
  activeReleaseId: null,
  metadataRevision: 1,
  liveMetadataRevision: 1,
};
const base = '/api/workspaces/ws-1/games';

describe('Poetry journal Studio', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [NativeStudioPage, StudioPage],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTestInstance({ kinds: ['poem'], labels: testLabels }),
        provideTestWorkspaces(),
        provideStubAuth(new StubAuthProvider().signIn()),
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: {
              paramMap: convertToParamMap({ gameId: draft.id }),
              queryParamMap: convertToParamMap({}),
            },
            queryParamMap: of(convertToParamMap({})),
          },
        },
      ],
    });
  });
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('creates only poetry and routes existing works to the native editor', async () => {
    const fixture = TestBed.createComponent(StudioPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http
      .expectOne((request) => request.url === base)
      .flush({ items: [draft], nextCursor: null, total: 1 });
    http.expectOne('/api/workspaces/ws-1/usage').flush({
      games: 1,
      publishedGames: 0,
      offlineGames: 0,
      retainedBytes: 0,
      deliveredBytesThisMonth: 0,
      limits: {},
    });
    await fixture.whenStable();
    fixture.detectChanges();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.textContent).toContain('New poem draft');
    expect(el.textContent).not.toMatch(/games|zip|players/i);
    expect(el.querySelector('a[href="/w/arcade/works/p-1"]')?.textContent).toContain('Manage poem');
  });

  it('lets a poem owner prepare a paid draft before publishing it', async () => {
    const fixture = TestBed.createComponent(NativeStudioPage);
    const http = TestBed.inject(HttpTestingController);
    fixture.detectChanges();
    http.expectOne(base + '/p-1').flush({
      ...draft,
      audience: 'Public',
      activeReleaseId: 'r1',
      creatorSales: true,
      saleBound: true,
    });
    (await vi.waitFor(() => http.expectOne(base + '/p-1/releases'))).flush([]);
    await fixture.whenStable();
    fixture.detectChanges();
    const listing = http.expectOne('/api/games/p-1/listing/status');
    expect(listing.request.body).toEqual({ kind: 'sale' });
    listing.flush({
      state: 'pending',
      kind: 'sale',
      label: 'Tide',
      amount: 250,
      revision: 1,
      version: 'r1',
      saleBound: true,
    });
    fixture.detectChanges();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelector('app-studio-selling')?.textContent).toContain('In review');
    expect(el.textContent).toContain('Only people with a license can open the full work.');
  });

  it('prepares an escaped text edition without a ZIP and keeps the exact line breaks', async () => {
    const fixture = TestBed.createComponent(NativeStudioPage);
    const http = TestBed.inject(HttpTestingController);
    const settle = async () => {
      await new Promise((resolve) => setTimeout(resolve));
      fixture.detectChanges();
    };
    fixture.detectChanges();
    http.expectOne(base + '/p-1').flush(draft);
    await settle();
    http.expectOne(base + '/p-1/releases').flush([]);
    await settle();
    const el: HTMLElement = fixture.nativeElement;
    const text = '   First\n\n<script>no()</script>';
    const write = (selector: string, value: string) => {
      const field = el.querySelector<HTMLInputElement>(selector)!;
      field.value = value;
      field.dispatchEvent(new Event('input'));
      fixture.detectChanges();
    };
    write('textarea[maxlength="65536"]', text);
    write('input[maxlength="160"]', 'A Poet');
    expect(el.querySelector('script')).toBeNull();
    expect(el.textContent).toContain('<script>no()</script>');
    const button = [...el.querySelectorAll('button')].find((b) =>
      b.textContent.includes('Save new edition')
    )!;
    expect(button.disabled).toBe(false);
    button.click();
    const request = http.expectOne(base + '/p-1/editions');
    expect(request.request.body).toMatchObject({
      stateToken: 'v1',
      author: 'A Poet',
      text,
      language: 'en',
    });
    request.flush({ releaseId: 'r1' });
    await settle();
    http.expectOne(base + '/p-1').flush({ ...draft, stateToken: 'v2', activeReleaseId: 'r1' });
    await settle();
    http.expectOne(base + '/p-1/releases').flush([{ id: 'r1', createdAt: '2026-01-01T00:00:00Z' }]);
    await settle();
    expect(el.querySelector('a[target="_blank"]')?.getAttribute('href')).toContain(
      '/poetry/p-1?preview=true&releaseId=r1'
    );
    expect(unsaved()).toBe(false);
  });

  it('keeps what was typed when somebody else saved the work meanwhile', async () => {
    const fixture = TestBed.createComponent(NativeStudioPage);
    const http = TestBed.inject(HttpTestingController);
    const settle = async () => {
      await new Promise((resolve) => setTimeout(resolve));
      fixture.detectChanges();
    };
    fixture.detectChanges();
    http.expectOne(base + '/p-1').flush(draft);
    await settle();
    http.expectOne(base + '/p-1/releases').flush([]);
    await settle();
    const el: HTMLElement = fixture.nativeElement;
    const button = (text: string) =>
      [...el.querySelectorAll('button')].find((b) => b.textContent.trim() === text)!;
    const title = () => el.querySelector<HTMLInputElement>('input[maxlength="200"]')!;
    title().value = 'High tide';
    title().dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button('Save listing').click();
    http
      .expectOne({ method: 'PUT', url: base + '/p-1' })
      .flush({ code: 'game-conflict' }, { status: 409, statusText: 'Conflict' });
    await settle();
    const latest = { ...draft, stateToken: 'v2', description: 'A sea poem', audience: 'Link' };
    http.expectOne(base + '/p-1').flush(latest);
    await settle();
    http.expectOne(base + '/p-1/releases').flush([]);
    await settle();
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('This work changed.');
    expect(title().value).toBe('High tide');
    expect(button('Save listing').disabled).toBe(true);

    button('Keep my edits').click();
    await settle();
    expect(el.textContent).not.toContain('This work changed.');
    expect(title().value).toBe('High tide');
    button('Save listing').click();
    const save = http.expectOne({ method: 'PUT', url: base + '/p-1' });
    expect(save.request.body).toMatchObject({
      stateToken: 'v2',
      title: 'High tide',
      description: 'A sea poem',
      audience: 'Link',
    });
    save.flush({ ...latest, title: 'High tide', stateToken: 'v3' });
    await settle();
    http.match(base + '/p-1').forEach((r) => r.flush({ ...latest, title: 'High tide' }));
    await settle();
    http.match(base + '/p-1/releases').forEach((r) => r.flush([]));
    await settle();
    expect(unsaved()).toBe(false);
  });
});

describe('Graphics Studio', () => {
  const graphic = { ...draft, kind: 'image', description: 'A gallery' };
  const url = base + '/' + draft.id;
  const raster = new File(['still'], 'blue.png', { type: 'image/png' });
  const svg = new File(['<svg/>'], 'circle.svg', { type: 'image/svg+xml' });

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    TestBed.configureTestingModule({
      imports: [NativeStudioPage],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTestInstance({ kinds: ['image'] }),
        provideTestWorkspaces(),
        provideStubAuth(new StubAuthProvider().signIn()),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ gameId: draft.id }) } },
        },
      ],
    });
  });
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  async function render(existing: unknown[] = [], ids: string[] = []) {
    const fixture = TestBed.createComponent(NativeStudioPage);
    const http = TestBed.inject(HttpTestingController);
    const el: HTMLElement = fixture.nativeElement;
    const tick = async (ms = 0) => {
      await vi.advanceTimersByTimeAsync(ms);
      fixture.detectChanges();
    };
    const reload = async (items: unknown[], versions: string[] = ids) => {
      http
        .expectOne(url)
        .flush({ ...graphic, activeReleaseId: versions.includes('live') ? 'live' : null });
      await tick();
      http
        .expectOne(url + '/releases')
        .flush(versions.map((id) => ({ id, createdAt: '2026-01-01T00:00:00Z' })));
      http.expectOne(url + '/media').flush({ items });
      await tick();
    };
    fixture.detectChanges();
    await reload(existing);
    if (ids.length) {
      http.expectOne('/api/works/' + draft.id + '?preview=true&releaseId=' + ids[0]).flush({
        edition: {
          author: 'A',
          language: 'en',
          tags: [],
          accessibility: [],
          mediaIds: [],
          coverIndex: 0,
        },
      });
      await tick();
    }
    const input = el.querySelector<HTMLInputElement>('input[type="file"]')!;
    const choose = (files: File[]) => {
      Object.defineProperty(input, 'files', { value: files, configurable: true });
      input.dispatchEvent(new Event('change'));
      fixture.detectChanges();
    };
    const button = (text: string, parent = el) =>
      [...parent.querySelectorAll('button')].find((b) => b.textContent.trim() === text)!;
    /** The names of the files that were chosen and aren't uploaded yet. */
    const files = () => [...el.querySelectorAll(':not(app-studio-color) > fieldset > legend')];
    const write = (field: HTMLInputElement, value: string) => {
      field.value = value;
      field.dispatchEvent(new Event('input'));
      fixture.detectChanges();
    };
    const upload = async (id: string, file: File, alt: string, caption: string | null) => {
      const request = http.expectOne({ method: 'POST', url: url + '/media' });
      const form: FormData = request.request.body;
      expect(form.get('file')).toBe(file);
      expect(form.get('altText')).toBe(alt);
      expect(form.get('caption')).toBe(caption);
      expect(form.get('kind')).toBe('illustration');
      request.flush({ id, status: 'Pending' });
      await tick();
      await tick(2000);
      return http.expectOne(url + '/media/' + id);
    };
    return { http, el, input, choose, button, files, write, tick, reload, upload };
  }

  it('only removes an inactive edition outside the editor after confirmation', async () => {
    const { el, button, tick, http, reload } = await render([], ['draft', 'live', 'older']);
    expect(el.textContent?.match(/Delete inactive edition/g)).toHaveLength(1);
    button('Delete inactive edition').click();
    await tick();
    http.expectNone((request) => request.method === 'DELETE');
    el.querySelector<HTMLButtonElement>('app-confirm-dialog [data-testid="confirm"]')!.click();
    http
      .expectOne({ method: 'DELETE', url: url + '/releases/older' })
      .flush({ status: 'deleting' });
    await tick();
    await reload([], ['draft', 'live']);
    expect(el.textContent).not.toContain('Delete inactive edition');
    expect(el.textContent).toContain('Edition removal queued');
  });

  it('reuses existing artwork when storage is full and protects files in saved editions', async () => {
    const existing = Array.from({ length: 16 }, (_, i) => ({
      id: String(i),
      altText: 'Graphic ' + i,
      status: 'Ready',
    }));
    const { input, el, button, tick, http, reload } = await render(existing);
    expect(input.disabled).toBe(true);
    expect(el.textContent).toContain('16 files per post');
    expect(button('Use existing artwork · Graphic 1').disabled).toBe(false);
    const removeFirst = async () => {
      button('Delete unused file').click();
      await tick();
      el.querySelector<HTMLButtonElement>('app-confirm-dialog [data-testid="confirm"]')!.click();
      return http.expectOne({ method: 'DELETE', url: url + '/media/0' });
    };
    (await removeFirst()).flush({ type: 'game-conflict' }, { status: 409, statusText: 'Conflict' });
    await tick();
    expect(el.textContent).toContain('Files used by saved editions cannot be deleted.');
    expect(input.disabled).toBe(true);
    (await removeFirst()).flush(null);
    await tick();
    await reload(existing.slice(1));
    expect(input.disabled).toBe(false);
    expect(el.textContent).not.toContain('Use existing artwork · Graphic 0');
  });

  it('limits the batch and SVG file size before any upload', async () => {
    const { el, input, choose, button, files } = await render();
    expect(input.multiple).toBe(true);
    expect(input.accept).toContain('image/svg+xml');
    choose([new File([new Uint8Array(512 * 1024 + 1)], 'large.svg')]);
    expect(el.textContent).toContain('512 KiB');
    choose(Array.from({ length: 9 }, () => raster));
    expect(el.textContent).toContain('Choose fewer files');
    expect(unsaved()).toBe(false);
    choose([raster, svg]);
    expect(unsaved()).toBe(true);
    expect(button('Upload graphics').disabled).toBe(true);
    expect(button('Save new edition').disabled).toBe(true);
    expect(files()).toHaveLength(2);
  });

  it('keeps the ready files and the pending metadata on failure, then saves one ordered edition', async () => {
    const { http, el, choose, button, files, write, tick, reload, upload } = await render();
    choose([raster, svg]);
    await tick();
    const entries = files().map((item) => item.parentElement!.querySelectorAll('input'));
    write(entries[0][0], ' Blue ');
    write(entries[1][0], 'An orange circle');
    write(entries[1][1], 'In motion');
    write(el.querySelector('input[maxlength="160"]')!, 'Jo');
    expect(button('Upload graphics').disabled).toBe(false);
    button('Upload graphics').click();
    const still = { id: 'a', status: 'Ready', altText: 'Blue' };
    (await upload('a', raster, 'Blue', null)).flush(still);
    await tick();
    await reload([still]);
    (await upload('b', svg, 'An orange circle', 'In motion')).flush({
      id: 'b',
      status: 'Failed',
      errorCode: 'invalid-image',
    });
    await tick();
    expect(el.textContent).toContain('self-contained SVG');
    expect(files()).toHaveLength(1);
    expect(files()[0].textContent).toContain('circle.svg');
    expect(button('Save new edition').disabled).toBe(true);
    button('Upload graphics').click();
    const moving = { id: 'c', status: 'Ready', altText: 'An orange circle', caption: 'In motion' };
    (await upload('c', svg, 'An orange circle', 'In motion')).flush(moving);
    await tick();
    await reload([moving, still]);
    expect(files()).toHaveLength(0);
    const cards = el.querySelectorAll('article');
    expect(cards[0].textContent).toContain('Blue');
    expect(cards[1].textContent).toContain('In motion');
    button('Set as cover', cards[1]).click();
    button('Earlier', cards[1]).click();
    await tick();
    expect(el.querySelector('article')?.textContent).toContain('In motion');
    expect(button('Save new edition').disabled).toBe(false);
    button('Save new edition').click();
    const request = http.expectOne(url + '/editions');
    expect(request.request.body).toMatchObject({
      author: 'Jo',
      mediaIds: ['c', 'a'],
      coverIndex: 0,
      stateToken: 'v1',
    });
    request.flush({ releaseId: 'r1' });
    await tick();
    await reload([moving, still]);
    expect(unsaved()).toBe(false);
  });
});
