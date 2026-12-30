import type { HttpRequest } from '@angular/common/http';
import { HttpTestingController, type TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { StubAuthProvider, provideStubAuth, provideTestApi } from '@jagveerllc/platform/testing';
import { ToastService, UnsavedChanges } from '@jagveerllc/platform/ui';
import type { PublicationKind } from '@/api/types';
import {
  type TestInstance,
  provideTestInstance,
  testLabels,
  withoutAuthoring,
} from '@/core/instance.testing';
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

  async function render(
    title: object = draft,
    releases: object[] = [],
    media: object[] = [],
    stored: object | null = null,
    customization: TestInstance['customization'] = {}
  ) {
    const auth = new StubAuthProvider().signIn();
    TestBed.configureTestingModule({
      imports: [StudioGamePage],
      providers: [
        provideRouter([]),
        provideTestApi({ workspaces: () => TestBed.inject(WorkspaceService) }),
        provideTestInstance({
          kinds: ['poem', 'image', 'track'],
          labels: testLabels,
          customization,
        }),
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
    /** What was done with the draft. The workspace takes all of it. */
    const drafts: { method: string; body: unknown }[] = [];
    const tick = async (ms = 0) => {
      await vi.advanceTimersByTimeAsync(ms);
      fixture.detectChanges();
      const change = (r: HttpRequest<unknown>) =>
        r.method !== 'GET' && r.url.startsWith(base + '/draft');
      for (const request of http.match(change)) {
        drafts.push({ method: request.request.method, body: request.request.body });
        request.flush({ revision: `d${drafts.length}` });
        await vi.advanceTimersByTimeAsync(0);
        fixture.detectChanges();
      }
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
    const opened = (id: string, content: object = {}, images: object[] = []) =>
      answer('GET', `/api/works/p-1?preview=true&releaseId=${id}`, {
        edition: { ...edition, ...content },
        images,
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
    await answer('GET', base + '/draft', stored, stored ? 200 : 204);
    const toast = vi.spyOn(TestBed.inject(ToastService), 'success');
    const unsaved = () => TestBed.inject(UnsavedChanges).any();
    return {
      ...{ answer, auth, button, choose, drafts, el, field, http, opened, save, state, tick },
      ...{ toast, unsaved, write },
    };
  }

  it.each([true, false])(
    'has the writing tools beside a poem only with authoring: %s',
    async (on) => {
      const { button, el, field, write } = await render(
        { ...draft, work: null },
        [],
        [],
        null,
        on ? {} : withoutAuthoring
      );
      await write(field('Poem'), 'Low tide');
      expect(!!el.querySelector('app-studio-inspector')).toBe(on);
      expect(!!button('Use selected lines as excerpt')).toBe(on);
      expect(field('Excerpt')).toBeTruthy();
    }
  );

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

  it.each(['saved version', 'edited draft'])(
    'keeps edits made during the listing save out of publication of a %s',
    async (source) => {
      const title = { ...live, isPublished: false, audience: 'Private' };
      const { button, drafts, el, field, http, opened, tick, write } = await render(title, [
        release('r1'),
      ]);
      await opened('r1', { text: 'Low tide' });
      if (source === 'edited draft') await write(field('Poem'), 'High tide');
      button('Publish poem').click();
      const details = http.expectOne({ method: 'PUT', url: base });
      await write(field('Poem'), 'Private correction');
      details.flush({ ...title, audience: 'Public', stateToken: 'v2' });
      await tick(2000);
      http.expectNone(base + '/editions');
      http.expectNone(base + '/publication');
      expect(el.querySelector('app-studio-publication [role="alert"]')?.textContent).toContain(
        'It changed meanwhile.'
      );
      expect(field('Poem').value).toBe('Private correction');
      expect(drafts.at(-1)?.body).toMatchObject({
        releaseId: 'r1',
        content: { edition: { text: 'Private correction' } },
      });
    }
  );

  it('keeps a shared draft that finishes opening during the listing save private', async () => {
    const title = { ...live, isPublished: false, audience: 'Private' };
    const { button, field, http, opened, tick } = await render(title, [release('r1')], [], {
      revision: 'd1',
      releaseId: 'r1',
      content: { edition: { text: 'Shared draft' } },
    });
    button('Publish poem').click();
    const details = http.expectOne({ method: 'PUT', url: base });
    await opened('r1', { text: 'Low tide' });
    details.flush({ ...title, audience: 'Public', stateToken: 'v2' });
    await tick();
    expect(field('Poem').value).toBe('Shared draft');
    http.expectNone(base + '/editions');
    http.expectNone(base + '/publication');
  });

  it('preserves a late edit while an edition is saving and stops before publication', async () => {
    const { button, drafts, field, http, tick, write } = await render({
      ...draft,
      audience: 'Public',
    });
    await write(field('Poem'), 'High tide');
    button('Publish poem').click();
    const saving = http.expectOne({ method: 'POST', url: base + '/editions' });
    expect(saving.request.body.text).toBe('High tide');
    await write(field('Poem'), 'Private correction');
    saving.flush({ releaseId: 'r1' });
    await tick();
    http.expectNone(base + '/publication');
    expect(field('Poem').value).toBe('Private correction');
    expect(drafts.at(-1)?.body).toMatchObject({
      releaseId: null,
      content: { edition: { text: 'Private correction' } },
    });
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

  it('opens the shared poem even when moderation has disabled delivery', async () => {
    const { field, http, save, write } = await render(
      { ...live, isHidden: true },
      [release('r1')],
      [],
      {
        revision: 'd1',
        content: { edition: { text: 'Private' }, pictures: {} },
        releaseId: 'r1',
      }
    );
    expect(field('Poem').value).toBe('Private');
    await write(field('Poem'), 'Private correction');
    expect(save().disabled).toBe(true);
    http.expectNone((r) => r.url.startsWith('/api/works/'));
  });

  const paidPoem = { ...live, activeReleaseId: 'r2', paid: true, price: 500 };
  const versions = [
    { ...release('r2', 2), version: 'Second version' },
    { ...release('r1'), version: 'First version' },
  ];

  it('checks the selected paid excerpt without opening that version in the editor', async () => {
    const { button, el, field, opened, state, tick } = await render(
      { ...paidPoem, isPublished: false },
      versions
    );
    const review = () => el.querySelector('app-publication-review')!.textContent;
    await opened('r2', { text: 'High tide\nAt dawn', excerpt: 'High tide' });
    expect(review()).toContain('High tide');
    expect(button('Publish poem').disabled).toBe(false);

    field('First version').click();
    await tick();
    expect(button('Publish poem').disabled).toBe(true);
    expect(review()).not.toContain('High tide');
    await opened('r1', { text: 'Low tide', excerpt: 'Low tide' });
    expect(field('Poem').value).toBe('High tide\nAt dawn');
    expect(review()).toContain('First version');
    expect(review()).toContain('Low tide');
    expect(state()).toContain('The excerpt is the whole poem');
    expect(button('Publish poem').disabled).toBe(true);

    field('Second version').click();
    await tick();
    expect(review()).toContain('High tide');
    expect(review()).not.toContain('Low tide');
    expect(button('Publish poem').disabled).toBe(false);
  });

  it('checks the newest saved version separately from Save and publish on a live graphic', async () => {
    const items = ['a', 'b'].map((id) => ({ id, altText: `Graphic ${id}`, status: 'Ready' }));
    const { button, el, opened, tick } = await render(
      { ...paidPoem, kind: 'image', activeReleaseId: 'r1' },
      versions,
      items
    );
    await opened('r2', { mediaIds: ['a', 'b'] }, items);
    button('Take it out of this version').click();
    await tick();
    const review = el.querySelector('app-publication-review')!.textContent;
    expect(review).toContain('Second version');
    expect(review).not.toContain('add at least one more for buyers');
    expect(button('Publish this version').disabled).toBe(false);
    expect(button('Save and publish').disabled).toBe(true);
    expect(button('Save version').disabled).toBe(false);
  });

  it('reviews and publishes the selected saved version of a live poem while keeping edits private', async () => {
    const { answer, button, el, field, http, opened, write } = await render(paidPoem, versions);
    await opened('r2', { text: 'High tide\nAt dawn', excerpt: 'High tide' });
    await write(field('Excerpt'), 'At dawn');
    field('First version').click();
    await opened('r1', { text: 'Low tide\nAt dusk', excerpt: 'Low tide' });
    const review = el.querySelector('app-publication-review')!.textContent;
    expect(review).toContain('First version');
    expect(review).toContain('Low tide');
    expect(review).not.toContain('At dawn');
    expect(review).not.toContain('New version from the current draft');

    button('Publish this version').click();
    const activated = await answer('PUT', base + '/active-release', null);
    expect(activated.body).toEqual({ releaseId: 'r1', stateToken: 'v1' });
    await answer('GET', base, { ...paidPoem, activeReleaseId: 'r1', stateToken: 'v2' });
    await answer('GET', base + '/releases', versions);
    http.expectNone(base + '/editions');
    expect(field('Excerpt').value).toBe('At dawn');
  });

  it('keeps an edited live listing separate from a private version save', async () => {
    const { answer, button, field, http, opened, tick, write } = await render(live, [
      release('r1'),
    ]);
    await opened('r1', { text: 'Low tide' });
    await write(field('Title'), 'Pending title');
    await write(field('Poem'), 'New verse');
    button('Save version').click();
    await tick();
    http.expectNone((r) => r.method === 'PUT' && r.url === base);
    await answer('POST', base + '/editions', { releaseId: 'r2' });
    await answer('GET', base, { ...live, stateToken: 'v2' });
    await answer('GET', base + '/releases', [release('r2', 2), release('r1')]);
    expect(field('Title').value).toBe('Pending title');
    expect(button('Update live listing')).toBeTruthy();
    http.expectNone(base + '/publication');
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
    expect(activated.body).toEqual({ releaseId: 'r3', stateToken: 'v3' });
    await answer('GET', base, { ...live, activeReleaseId: 'r3', stateToken: 'v4' });
    await answer('GET', base + '/releases', all);
    expect(el.querySelector('[data-testid="newer-version"]')).toBeNull();
  });

  it('keeps a newly saved poem private when another editor switched the live version during save', async () => {
    const { answer, button, el, field, http, opened, write } = await render(live, [release('r1')]);
    await opened('r1', { text: 'Low tide' });
    await write(field('Poem'), 'Spring tide');
    button('Save and publish').click();
    await answer('POST', base + '/editions', { releaseId: 'r3' });
    await answer('GET', base, { ...live, activeReleaseId: 'r2', stateToken: 'changed' });
    await answer('GET', base + '/releases', [release('r3', 3), release('r2', 2), release('r1')]);
    http.expectNone(base + '/active-release');
    expect(el.querySelector('app-studio-publication [role="alert"]')?.textContent).toContain(
      'It changed meanwhile.'
    );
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

  it('uploads pictures as they are chosen, and saves what was written about them with the version', async () => {
    const page = await render({ ...draft, kind: 'image', audience: 'Unlisted' });
    const { answer, button, choose, el, field, http, save, state, tick, write } = page;
    const upload = async (id: string, file: File) => {
      const { body } = await answer('POST', base + '/media', {
        id,
        status: 'Pending',
        altText: '',
      });
      const form = body as FormData;
      expect(form.get('file')).toBe(file);
      expect(form.get('kind')).toBe('illustration');
    };
    const cards = () => [...el.querySelectorAll('article')];
    const shown = () => cards().map((card) => field('What it shows', card).value);
    expect(state()).toBe('Add a graphic first.');
    await choose([raster, svg]);
    expect(el.textContent).toContain('Uploading blue.png and 1 more…');
    expect(page.unsaved()).toBe(true);
    expect(state()).toBe('Wait until your files are here.');
    await upload('a', raster);
    // The first can be described while the second is on its way.
    await write(field('What it shows', cards()[0]), ' Blue ');
    await upload('b', svg);
    expect(save().disabled).toBe(true);
    await tick(2000);
    await answer('GET', base + '/media/a', { id: 'a', status: 'Ready', altText: '' });
    await answer('GET', base + '/media/b', {
      id: 'b',
      status: 'Failed',
      errorCode: 'invalid-image',
    });
    // What isn't accepted leaves the version, and the rest stays.
    expect(el.textContent).toContain('circle.svg: Use a self-contained SVG');
    expect(shown()).toEqual([' Blue ']);

    await choose([svg]);
    await upload('c', svg);
    await tick(2000);
    await answer('GET', base + '/media/c', { id: 'c', status: 'Ready', altText: '' });
    expect(state()).toBe('Describe each picture.');
    await write(field('What it shows', cards()[1]), 'An orange circle');
    await write(field('Caption', cards()[1]), 'In motion');
    button('Set as cover', cards()[1]).click();
    button('Earlier', cards()[1]).click();
    await tick();
    expect(shown()).toEqual(['An orange circle', ' Blue ']);
    save().click();
    const words = await answer('PATCH', base + '/media/c', {
      id: 'c',
      status: 'Ready',
      altText: 'An orange circle',
      caption: 'In motion',
    });
    expect(words.body).toEqual({ altText: 'An orange circle', caption: 'In motion' });
    const more = await answer('PATCH', base + '/media/a', {
      id: 'a',
      status: 'Ready',
      altText: 'Blue',
    });
    expect(more.body).toEqual({ altText: 'Blue', caption: null });
    const { body } = await answer('POST', base + '/editions', { releaseId: 'r1' });
    expect(body).toEqual({ ...edition, mediaIds: ['c', 'a'], coverIndex: 0 });
    await tick();
    await answer('GET', base, { ...draft, kind: 'image', activeReleaseId: 'r1', stateToken: 'v2' });
    await answer('GET', base + '/releases', [release('r1')]);
    expect(page.unsaved()).toBe(false);
    http.expectNone((r) => r.method === 'PATCH');
  });

  it('changes what a picture says without another upload', async () => {
    const item = { id: 'a', altText: 'Blue', caption: null, status: 'Ready' };
    const page = await render({ ...live, kind: 'image' }, [release('r1')], [item]);
    const { answer, el, field, opened, save, write } = page;
    await opened('r1', { mediaIds: ['a'] }, [item]);
    expect(save()).toBeNull();
    await write(field('What it shows', el.querySelector('article')!), 'A blue sea');
    save().click();
    await answer('PATCH', base + '/media/a', { ...item, altText: 'A blue sea' });
    const { body } = await answer('POST', base + '/editions', { releaseId: 'r2' });
    expect(body).toMatchObject({ mediaIds: ['a'] });
    await answer('GET', base, { ...live, kind: 'image', stateToken: 'v2' });
    await answer('GET', base + '/releases', [release('r2', 2), release('r1')]);
    expect(save()).toBeNull();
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
    expect(field('What it shows').value).toBe('Graphic 1');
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

  it('recovers a pending recording and keeps the prior recording and credit when processing fails', async () => {
    const { answer, button, tick, el, http } = await render({ ...draft, kind: 'track' }, [], [], {
      revision: 'd0',
      releaseId: null,
      content: {
        edition: { ...edition, audioId: 'first', clipAudioId: 'preview' },
        pictures: {},
        master: { id: 'first', credit: 'Old credit' },
        pending: { id: 'replacement', credit: 'New credit' },
      },
    });
    await tick(2000);
    await answer('GET', base + '/audio/replacement', { id: 'replacement', status: 'Failed' });
    expect(el.querySelector<HTMLTextAreaElement>('textarea[readonly]')?.value).toBe('Old credit');
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:song');
    vi.spyOn(URL, 'revokeObjectURL').mockReturnValue();
    button('Listen to the recording').click();
    await answer('GET', base + '/audio/first/stream', new Blob(['song']));
    http.expectNone(base + '/audio/replacement/stream');
  });

  it('uploads a recording at once, and cuts a sample from it afterwards', async () => {
    const page = await render({ ...draft, kind: 'track', audience: 'Unlisted' });
    const { answer, button, choose, el, field, http, save, state, tick, write } = page;
    expect(state()).toBe('Choose the recording first.');
    const song = new File(['sound'], 'song.mp3', { type: 'audio/mpeg' });
    await choose([song], field('Recording'));
    const sent = await answer('POST', base + '/audio', { id: 'full', clipAudioId: null });
    expect(sent.body).toBe(song);
    expect(sent.headers.get('Content-Type')).toBe('audio/mpeg');
    await write(field('Lyrics'), 'La la');
    expect(state()).toBe('Wait until your files are here.');
    await tick(2000);
    await answer('GET', base + '/audio/full', { id: 'full', status: 'Ready' });
    expect(state()).toContain('What you changed is saved first.');

    await write(field('Length'), '40');
    button('Cut the sample').click();
    await tick();
    expect(el.textContent).toContain('5 to 30 seconds long');
    http.expectNone(base + '/audio/full/clips');
    // It starts where the recording plays, which is there before a version has it.
    const listen = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:song');
    vi.spyOn(URL, 'revokeObjectURL').mockReturnValue();
    button('Listen to the recording').click();
    await answer('GET', base + '/audio/full/stream', new Blob(['sound']));
    const player = el.querySelector('audio')!;
    expect(player.src).toBe('blob:song');
    Object.defineProperty(player, 'currentTime', { value: 12.7 });
    player.dispatchEvent(new Event('timeupdate'));
    await tick();
    button('Start it where the recording plays now').click();
    await tick();
    expect(field('Starts at').value).toBe('12');
    listen.mockClear();
    await write(field('Length'), '20');
    button('Cut the sample').click();
    const cut = await answer('POST', base + '/audio/full/clips', { clipAudioId: 'part' });
    expect(cut.body).toEqual({ startSeconds: 12, durationSeconds: 20 });
    expect(el.textContent).toContain('It has a sample');
    button('Listen to the sample').click();
    await answer('GET', base + '/audio/part/stream', new Blob(['part']));
    expect(listen).toHaveBeenCalledOnce();
    save().click();
    const { body } = await answer('POST', base + '/editions', { releaseId: 'r1' });
    expect(body).toMatchObject({ audioId: 'full', clipAudioId: 'part', lyrics: 'La la' });
    await tick();
    await answer('GET', base, { ...draft, kind: 'track', activeReleaseId: 'r1', stateToken: 'v2' });
    await answer('GET', base + '/releases', [release('r1')]);
    expect(page.unsaved()).toBe(false);
  });

  it('keeps what is written as a draft, and lets go of it once a version has it', async () => {
    const page = await render(draft);
    const { answer, drafts, el, field, save, tick, unsaved, write } = page;
    const said = () => el.querySelector('[data-testid="draft-state"]')!.textContent!.trim();
    await write(field('Poem'), 'High');
    await write(field('Poem'), 'High tide');
    expect([said(), unsaved()]).toEqual(['Saving the draft…', true]);
    await tick(2000);
    expect(drafts).toEqual([
      {
        method: 'PUT',
        body: {
          content: { edition: { ...edition, text: 'High tide' }, pictures: {} },
          releaseId: null,
          revision: null,
          files: [],
        },
      },
    ]);
    // It can be left now, though no version has it.
    expect([said(), unsaved()]).toEqual(['Your draft is saved in the workspace.', false]);
    save().click();
    await answer('POST', base + '/editions', { releaseId: 'r1' });
    await tick();
    expect(drafts.at(-1)!.method).toBe('DELETE');
    await answer('GET', base, { ...draft, activeReleaseId: 'r1', stateToken: 'v2' });
    await answer('GET', base + '/releases', [release('r1')]);
    expect([said(), unsaved()]).toEqual(['', false]);
  });

  it('goes on with a draft, says when there is a newer version, and can discard it', async () => {
    const stored = {
      content: { edition: { ...edition, text: 'Spring tide' } },
      releaseId: 'r1',
      revision: 'd0',
    };
    const page = await render(live, [release('r2', 2), release('r1')], [], stored);
    const { button, drafts, el, field, opened, tick } = page;
    await opened('r2', { text: 'High tide' });
    expect(field('Poem').value).toBe('Spring tide');
    const note = el.querySelector('app-draft-note')!;
    expect(note.textContent).toContain('There is a newer version than the one this draft');
    button('Discard the draft').click();
    await tick();
    el.querySelector<HTMLButtonElement>('app-confirm-dialog [data-testid="confirm"]')!.click();
    await opened('r2', { text: 'High tide' });
    await tick();
    expect(field('Poem').value).toBe('High tide');
    expect(drafts).toEqual([{ method: 'DELETE', body: null }]);
    expect(note.textContent!.trim()).toBe('');
  });

  it('says what the free part of a graphic still misses before it can be sold', async () => {
    const items = ['a', 'b'].map((id) => ({ id, altText: `Graphic ${id}`, status: 'Ready' }));
    const paid = { ...draft, kind: 'image', audience: 'Public', creatorSales: true };
    const page = await render({ ...paid, paid: true, price: 500 }, [release('r1')], items);
    const { answer, button, opened, state, tick } = page;
    await opened('r1', { mediaIds: ['a'] }, [items[0]]);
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
