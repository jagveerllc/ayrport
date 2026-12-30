import { HttpTestingController, type TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { StubAuthProvider, provideStubAuth, provideTestApi } from '@jagveerllc/platform/testing';
import { ToastService, UnsavedChanges } from '@jagveerllc/platform/ui';
import type { PublicationKind } from '@/api/types';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { provideTestWorkspaces } from '@/core/workspaces/workspace.testing';
import { StudioGamePage } from './studio-game.page';

const base = '/api/workspaces/ws-1/games/p-1';
const work = {
  author: 'A Poet',
  language: 'en',
  minutes: 0,
  narrated: false,
  credits: '',
  license: '',
  process: '',
  accessibility: [],
};
const draft = {
  id: 'p-1',
  slug: 'tide',
  title: 'Tide',
  description: 'About the sea',
  kind: 'poem' as PublicationKind,
  work,
  tags: [],
  contentNotes: '',
  isPublished: false,
  hasValidatedRelease: false,
  audience: 'Private',
  isHidden: false,
  stateToken: 'v1',
  activeReleaseId: null as string | null,
  metadataRevision: 1,
  liveMetadataRevision: 1,
};
const live = {
  ...draft,
  audience: 'Public',
  isPublished: true,
  hasValidatedRelease: true,
  activeReleaseId: 'r1',
};
const release = (id: string, day = 1) => ({ id, createdAt: `2026-01-0${day}T00:00:00Z` });
const edition = {
  text: null,
  excerpt: null,
  direction: 'auto',
  mediaIds: [],
  coverIndex: 0,
  allowDownload: false,
  audioId: null,
  clipAudioId: null,
  lyrics: null,
};
const raster = new File(['still'], 'blue.png', { type: 'image/png' });
const svg = new File(['<svg/>'], 'circle.svg', { type: 'image/svg+xml' });

/** The page of a poem, a graphic or a track, where it is also made. */
describe('A poem, graphic or track in the Studio', () => {
  // Only the wait between two questions about an upload.
  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout'] }));
  afterEach(() => {
    vi.useRealTimers();
    const http = TestBed.inject(HttpTestingController);
    for (const request of http.match(base + '/retention')) request.flush({ releases: [] });
    http.verify();
  });

  async function render(title: object = draft, releases: object[] = [], media: object[] = []) {
    const auth = new StubAuthProvider().signIn();
    TestBed.configureTestingModule({
      imports: [StudioGamePage],
      providers: [
        provideRouter([]),
        provideTestApi({ workspaces: () => TestBed.inject(WorkspaceService) }),
        provideTestInstance({ kinds: ['poem', 'image', 'track'], labels: testLabels }),
        provideTestWorkspaces(),
        provideStubAuth(auth),
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: {
              paramMap: convertToParamMap({ gameId: 'p-1' }),
              queryParamMap: convertToParamMap({}),
            },
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(StudioGamePage);
    const http = TestBed.inject(HttpTestingController);
    const el: HTMLElement = fixture.nativeElement;
    const tick = async (ms = 0) => {
      await vi.advanceTimersByTimeAsync(ms);
      fixture.detectChanges();
    };
    /** Answers a request, which can come a few steps after the answer before it. */
    const answer = async (method: string, url: string, body: object | null, status = 200) => {
      let request!: TestRequest;
      for (let step = 0; !request; step++) {
        [request] = http.match((r) => r.method === method && r.urlWithParams === url);
        if (!request && step > 9) http.expectOne({ method, url });
        if (!request) await tick();
      }
      request.flush(body, { status, statusText: String(status) });
      await tick();
      return request.request;
    };
    const { kind } = title as typeof draft;
    const opened = (id: string, content: object = {}) =>
      answer('GET', `/api/works/p-1?preview=true&releaseId=${id}`, {
        edition: { ...edition, ...content },
      });
    const button = (text: string, parent: ParentNode = el) =>
      [...parent.querySelectorAll('button')].find(
        (b) => (b.getAttribute('aria-label') ?? b.textContent.trim()) === text
      )!;
    const field = (text: string, parent: ParentNode = el) => {
      const label = [...parent.querySelectorAll('label')].find((l) =>
        l.textContent.trim().startsWith(text)
      )!;
      return (
        label.querySelector<HTMLInputElement>('input, textarea, select') ??
        el.querySelector<HTMLInputElement>('#' + label.htmlFor)!
      );
    };
    const write = async (input: HTMLInputElement, value: string) => {
      input.value = value;
      input.dispatchEvent(new Event('input'));
      await tick();
    };
    const choose = async (files: File[], input = field('Add graphics')) => {
      Object.defineProperty(input, 'files', {
        value: { ...files, length: files.length, item: (i: number) => files[i] ?? null },
        configurable: true,
      });
      input.dispatchEvent(new Event('change'));
      await tick();
    };
    const save = () =>
      el.querySelector<HTMLButtonElement>('[data-testid="save-bar"] button[type="submit"]')!;
    const state = () => el.querySelector('[data-testid="publish-state"]')?.textContent?.trim();
    fixture.detectChanges();
    await answer('GET', base, title);
    await answer('GET', base + '/releases', releases);
    if (kind !== 'poem') await answer('GET', base + '/media', { items: media });
    const toast = vi.spyOn(TestBed.inject(ToastService), 'success');
    const unsaved = () => TestBed.inject(UnsavedChanges).any();
    return {
      ...{ answer, auth, button, choose, el, field, http, opened, save, state, tick, toast },
      ...{ unsaved, write },
    };
  }

  it('publishes a new poem as it is on the page: the details, then the version, then live', async () => {
    const page = await render({ ...draft, work: null });
    const { answer, button, el, field, http, state, write } = page;
    // It opens on the poem. A draft is private, but the page offers everyone and doesn't call that a change.
    expect(el.querySelector('#work')!.hasAttribute('hidden')).toBe(false);
    expect(el.textContent).not.toMatch(/\bcover\b|\bZIP\b|artwork|scoreboard/i);
    expect(page.unsaved()).toBe(false);
    expect(page.save()).toBeNull();
    expect(state()).toBe('Write the poem first.');
    const text = '   First\n\n<script>no()</script>';
    await write(field('Poem'), text);
    expect(el.querySelector('script')).toBeNull();
    expect(state()).toBe('Enter the byline.');
    await write(field('Byline'), ' A Poet ');
    expect(state()).toContain('What you changed is saved first.');

    button('Publish poem').click();
    const details = await answer('PUT', base, { ...draft, audience: 'Public', stateToken: 'v2' });
    expect(details.body).toMatchObject({ stateToken: 'v1', audience: 'Public', work });
    http.expectNone(base + '/publication');
    const version = await answer('POST', base + '/editions', { releaseId: 'r1' });
    expect(version.body).toEqual({ ...edition, text });
    const saved = { ...live, isPublished: false, stateToken: 'v3' };
    await answer('GET', base, saved);
    await answer('GET', base + '/releases', [release('r1')]);
    const published = await answer('PUT', base + '/publication', { ...saved, isPublished: true });
    expect(published.body).toMatchObject({
      published: true,
      expected: { audience: 'Public', activeReleaseId: 'r1' },
    });
    expect(page.toast).toHaveBeenCalledWith('Published.');
    expect(page.unsaved()).toBe(false);
    expect(button('Take poem offline')).toBeTruthy();
    expect(button('Publish poem')).toBeUndefined();
    http.expectNone(base + '/active-release');
  });

  it('publishes nothing when the version could not be saved, and keeps what was written', async () => {
    const { answer, button, el, field, http, write } = await render({
      ...draft,
      audience: 'Unlisted',
    });
    await write(field('Poem'), 'High and low');
    button('Publish poem').click();
    await answer('POST', base + '/editions', { detail: 'This Ayrport is full.' }, 400);
    http.expectNone(base + '/publication');
    expect(el.textContent).toContain('This Ayrport is full.');
    expect(el.textContent).toContain('Something couldn’t be saved, so nothing was published.');
    expect(field('Poem').value).toBe('High and low');
  });

  it('saves a new version of a live poem, and publishes it only when asked', async () => {
    const { answer, button, el, field, http, opened, save, tick, toast, write } = await render(
      live,
      [release('r1')]
    );
    await opened('r1', { text: 'Low tide' });
    expect(field('Poem').value).toBe('Low tide');
    await write(field('Poem'), 'High tide');
    expect(el.querySelector('[data-testid="save-bar"]')!.textContent).toContain(
      'Readers keep the live version until you publish this one.'
    );
    save().click();
    await answer('POST', base + '/editions', { releaseId: 'r2' });
    await answer('GET', base, { ...live, stateToken: 'v2' });
    await answer('GET', base + '/releases', [release('r2', 2), release('r1')]);
    expect(toast).toHaveBeenCalledWith('Saved as a new version, which isn’t live yet.');
    expect(save()).toBeNull();
    const newer = el.querySelector('[data-testid="newer-version"]')!;
    expect(newer.textContent).toContain('is saved but not live');
    http.expectNone(base + '/active-release');

    await write(field('Poem'), 'Spring tide');
    button('Save and publish').click();
    await answer('POST', base + '/editions', { releaseId: 'r3' });
    await answer('GET', base, { ...live, stateToken: 'v3' });
    const all = [release('r3', 3), release('r2', 2), release('r1')];
    await answer('GET', base + '/releases', all);
    const activated = await answer('PUT', base + '/active-release', {
      ...live,
      activeReleaseId: 'r3',
    });
    expect(activated.body).toMatchObject({ releaseId: 'r3' });
    await answer('GET', base, { ...live, activeReleaseId: 'r3', stateToken: 'v4' });
    await answer('GET', base + '/releases', all);
    expect(el.querySelector('[data-testid="newer-version"]')).toBeNull();
  });

  it('asks before an older version takes the place of what isn’t saved', async () => {
    const { button, el, field, opened, write } = await render(live, [
      release('r2', 2),
      release('r1'),
    ]);
    await opened('r2', { text: 'High tide' });
    await write(field('Poem'), 'Spring tide');
    button('Open in the editor').click();
    await vi.advanceTimersByTimeAsync(0);
    const confirm = () =>
      el.querySelector<HTMLButtonElement>('app-confirm-dialog [data-testid="confirm"]')!;
    await vi.waitFor(() => expect(confirm()).toBeTruthy());
    expect(field('Poem').value).toBe('Spring tide');
    confirm().click();
    await opened('r1', { text: 'Low tide' });
    expect(field('Poem').value).toBe('Low tide');
  });

  it('keeps what was typed when somebody else changed the title meanwhile', async () => {
    const { answer, button, el, field, save, tick, unsaved, write } = await render(
      { ...draft, audience: 'Unlisted' },
      []
    );
    await write(field('Title'), 'High tide');
    save().click();
    await answer('PUT', base, { code: 'game-conflict' }, 409);
    const latest = { ...draft, audience: 'Unlisted', stateToken: 'v2', description: 'Of the moon' };
    await answer('GET', base, latest);
    expect(el.querySelector('[role="alert"]')!.textContent).toContain('This poem changed.');
    expect(field('Title').value).toBe('High tide');
    expect(save().disabled).toBe(true);
    button('Keep my edits').click();
    await tick();
    save().click();
    const saved = { ...latest, title: 'High tide', stateToken: 'v3' };
    const { body } = await answer('PUT', base, saved);
    expect(body).toMatchObject({
      stateToken: 'v2',
      title: 'High tide',
      description: 'Of the moon',
      audience: 'Unlisted',
    });
    expect(unsaved()).toBe(false);
  });

  it('forgets what was written when the person signs out', async () => {
    const { auth, el, field, tick, write } = await render();
    await write(field('Poem'), 'Private words');
    auth.user.set(null);
    await tick();
    expect(el.textContent).toContain('Your access changed.');
    expect(el.querySelector('textarea')).toBeNull();
  });

  it('uploads the pictures that were chosen, keeps their order and cover, and saves one version', async () => {
    const page = await render({ ...draft, kind: 'image', audience: 'Unlisted' });
    const { answer, button, choose, el, field, http, save, state, tick, write } = page;
    const upload = async (id: string, file: File, alt: string, caption: string | null) => {
      const { body } = await answer('POST', base + '/media', { id, status: 'Pending' });
      const form = body as FormData;
      expect(form.get('file')).toBe(file);
      expect(form.get('altText')).toBe(alt);
      expect(form.get('caption')).toBe(caption);
      expect(form.get('kind')).toBe('illustration');
      await tick(2000);
    };
    const files = () => [...el.querySelectorAll('app-studio-work fieldset fieldset')];
    expect(state()).toBe('Add a graphic first.');
    await choose([raster, svg]);
    expect(files().map((file) => file.querySelector('legend')!.textContent)).toEqual([
      'blue.png',
      'circle.svg',
    ]);
    expect(page.unsaved()).toBe(true);
    expect(save().disabled).toBe(true);
    expect(state()).toBe('Describe each picture you chose.');
    await write(field('What it shows', files()[0]), ' Blue ');
    await write(field('What it shows', files()[1]), 'An orange circle');
    await write(field('Caption', files()[1]), 'In motion');
    save().click();
    const still = { id: 'a', status: 'Ready', altText: 'Blue' };
    await upload('a', raster, 'Blue', null);
    await answer('GET', base + '/media/a', still);
    await answer('GET', base + '/media', { items: [still] });
    await upload('b', svg, 'An orange circle', 'In motion');
    await answer('GET', base + '/media/b', {
      id: 'b',
      status: 'Failed',
      errorCode: 'invalid-image',
    });
    // What worked stays, and nothing was saved.
    http.expectNone(base + '/editions');
    expect(el.textContent).toContain('self-contained SVG');
    expect(files()).toHaveLength(1);

    button('Upload now').click();
    const moving = { id: 'c', status: 'Ready', altText: 'An orange circle', caption: 'In motion' };
    await upload('c', svg, 'An orange circle', 'In motion');
    await answer('GET', base + '/media/c', moving);
    await answer('GET', base + '/media', { items: [moving, still] });
    expect(files()).toHaveLength(0);
    const cards = el.querySelectorAll('article');
    expect([...cards].map((card) => card.getAttribute('aria-label'))).toEqual([
      'Blue',
      'An orange circle',
    ]);
    button('Set as cover', cards[1]).click();
    button('Earlier', cards[1]).click();
    await tick();
    expect(el.querySelector('article')!.getAttribute('aria-label')).toBe('An orange circle');
    save().click();
    const { body } = await answer('POST', base + '/editions', { releaseId: 'r1' });
    expect(body).toMatchObject({ mediaIds: ['c', 'a'], coverIndex: 0 });
    await answer('GET', base, { ...draft, kind: 'image', activeReleaseId: 'r1', stateToken: 'v2' });
    await answer('GET', base + '/releases', [release('r1')]);
    expect(page.unsaved()).toBe(false);
  });

  it('refuses too many or too large pictures before any upload', async () => {
    const { choose, el, field, unsaved } = await render({ ...draft, kind: 'image' });
    expect(field('Add graphics').multiple).toBe(true);
    expect(field('Add graphics').accept).toContain('image/svg+xml');
    await choose([new File([new Uint8Array(512 * 1024 + 1)], 'large.svg')]);
    expect(el.textContent).toContain('up to 512 KiB');
    await choose(Array.from({ length: 9 }, () => raster));
    expect(el.textContent).toContain('Choose fewer files');
    expect(unsaved()).toBe(false);
  });

  it('uses a picture again, and deletes one that no version has', async () => {
    const items = Array.from({ length: 16 }, (_, i) => ({
      id: String(i),
      altText: `Graphic ${i}`,
      status: 'Ready',
    }));
    const page = await render({ ...draft, kind: 'image' }, [], items);
    const { answer, button, el, field, tick } = page;
    expect(field('Add graphics').disabled).toBe(true);
    button('Use Graphic 1').click();
    await tick();
    expect(el.querySelector('article')!.getAttribute('aria-label')).toBe('Graphic 1');
    const remove = async (status: number, body: object | null) => {
      button('Delete Graphic 0').click();
      await tick();
      el.querySelector<HTMLButtonElement>('app-confirm-dialog [data-testid="confirm"]')!.click();
      await answer('DELETE', base + '/media/0', body, status);
    };
    await remove(409, { code: 'game-conflict' });
    expect(el.textContent).toContain('A saved version may use this file.');
    await remove(204, null);
    await answer('GET', base + '/media', { items: items.slice(1) });
    expect(field('Add graphics').disabled).toBe(false);
    expect(button('Use Graphic 0')).toBeUndefined();
  });

  it('uploads a recording with a sample as part of saving a track', async () => {
    const page = await render({ ...draft, kind: 'track', audience: 'Unlisted' });
    const { answer, choose, el, field, save, state, tick, write } = page;
    expect(state()).toBe('Choose the recording first.');
    const song = new File(['sound'], 'song.mp3', { type: 'audio/mpeg' });
    await choose([song], field('Recording'));
    field('Cut a sample').click();
    await tick();
    await write(field('Starts at'), '12');
    await write(field('Length'), '20');
    await write(field('Lyrics'), 'La la');
    save().click();
    const sent = await answer('POST', base + '/audio?clipStartSeconds=12&clipDurationSeconds=20', {
      id: 'full',
      status: 'Pending',
      clipAudioId: 'part',
    });
    expect(sent.body).toBe(song);
    expect(sent.headers.get('Content-Type')).toBe('audio/mpeg');
    await tick(2000);
    await answer('GET', base + '/audio/full', { id: 'full', status: 'Ready' });
    const { body } = await answer('POST', base + '/editions', { releaseId: 'r1' });
    expect(body).toMatchObject({ audioId: 'full', clipAudioId: 'part', lyrics: 'La la' });
    await answer('GET', base, { ...draft, kind: 'track', activeReleaseId: 'r1', stateToken: 'v2' });
    await answer('GET', base + '/releases', [release('r1')]);
    expect(el.textContent).toContain('It has a sample.');
    expect(page.unsaved()).toBe(false);
  });

  it('says what the free part of a graphic still misses before it can be sold', async () => {
    const items = ['a', 'b'].map((id) => ({ id, altText: `Graphic ${id}`, status: 'Ready' }));
    const paid = { ...draft, kind: 'image', audience: 'Public', creatorSales: true };
    const page = await render({ ...paid, paid: true, price: 500 }, [release('r1')], items);
    const { answer, button, opened, state, tick } = page;
    await opened('r1', { mediaIds: ['a'] });
    const policy = {
      basisPoints: 1000,
      minimumCents: 100,
      maximumCents: 5000,
      payoutCents: 2500,
      holdDays: 14,
    };
    await answer('GET', '/api/games/p-1/listing', {
      policy,
      state: 'new',
      version: 'none',
      seller: 'ready',
    });
    expect(state()).toContain('add at least one more for buyers');
    button('Use Graphic b').click();
    await tick();
    expect(state()).toContain('What you changed is saved first.');
  });
});
