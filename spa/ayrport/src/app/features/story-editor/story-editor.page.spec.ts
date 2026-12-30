import { readFileSync } from 'node:fs';
import { HttpClient } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { UPLOAD_HTTP } from '@jagveerllc/platform/http';
import { StubAuthProvider, provideStubAuth, provideTestApi } from '@jagveerllc/platform/testing';
import { UnsavedChanges } from '@jagveerllc/platform/ui';
import { strFromU8, strToU8, unzipSync, zipSync } from 'fflate';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { type TestInstance, provideTestInstance, withoutAuthoring } from '@/core/instance.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { StudioBuildUploadComponent, type GameUpload } from '@/features/studio/studio-build-upload';
import { edit, write, type EditedStory, type Story } from './story';
import { sha256 } from './story-files';
import { openStory } from './story-package';
import { StoryEditorPage } from './story-editor.page';

const base = '/api/workspaces/ws_1/games/g-1';
const uploadId = '0f0e0d0c-0b0a-4909-8807-060504030201';
const game = {
  id: 'g-1',
  kind: 'story',
  slug: 'the-door',
  title: 'The door',
  isHidden: false,
  work: { language: 'de' },
};
const tools = readFileSync('public/sdk/ayrport-stories.zip');
const buffer = (bytes: Uint8Array) => new Uint8Array(bytes).buffer;
const scene = (id: string, more: object) => ({
  id,
  title: id,
  description: id,
  text: ['Rain.'],
  durationSeconds: 5,
  ...more,
});
const build = (story: Partial<Story>, files: Record<string, Uint8Array> = {}) =>
  buffer(
    zipSync({
      ...files,
      'story.json': strToU8(
        JSON.stringify({
          formatVersion: 1,
          id: 'the-door',
          title: 'Built before',
          language: 'de',
          start: 'door',
          scenes: [scene('door', { next: 'hall' }), scene('hall', {})],
          ...story,
        })
      ),
    })
  );

/** The scenes of `build` as the editor writes them. */
const writtenScenes = [
  scene('door', { paragraphIds: ['p-1'], next: 'hall' }),
  scene('hall', { paragraphIds: ['p-1'] }),
] as unknown as Story['scenes'];

/** Answers a request that is made a few steps later. */
const answer = async (http: HttpTestingController, url: string, body: ArrayBuffer) =>
  (await vi.waitFor(() => http.expectOne(url))).flush(body);

describe('StoryEditorPage', () => {
  /** The draft as the workspace has it, and its files. */
  let stored: { content: object; releaseId: string | null; revision: string } | null;
  let kept: Map<string, Blob>;
  beforeEach(() => {
    stored = null;
    kept = new Map();
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:picture');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
  });
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    sessionStorage.clear();
    vi.useRealTimers();
  });

  async function render(
    releases: { id: string }[] = [],
    loaded: object = game,
    requested?: string,
    canPublish = true,
    storyExcerpts = true,
    customization: TestInstance['customization'] = {}
  ) {
    TestBed.configureTestingModule({
      imports: [StoryEditorPage],
      providers: [
        provideRouter([]),
        provideTestApi({ workspaces: () => TestBed.inject(WorkspaceService) }),
        { provide: UPLOAD_HTTP, useExisting: HttpClient },
        provideTestInstance({ kinds: ['game', 'story'], storyExcerpts, customization }),
        provideStubAuth(new StubAuthProvider().signIn()),
        provideTestWorkspaces([
          testWorkspace({ id: 'ws_1', slug: 'mine', role: 'Owner', canPublish }),
        ]),
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: {
              paramMap: convertToParamMap({ gameId: 'g-1' }),
              queryParamMap: convertToParamMap(requested ? { release: requested } : {}),
            },
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(StoryEditorPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(base).flush(loaded);
    http
      .expectOne(`${base}/draft`)
      .flush(stored, { headers: { 'X-Ayrport-Release-Revision': '1' } });
    (await vi.waitFor(() => http.expectOne(`${base}/releases`))).flush(releases);
    return editor(fixture, http);
  }

  /** The workspace takes and gives what the editor asks. */
  function serve(http: HttpTestingController): void {
    for (const request of http.match((r) => r.url.startsWith(`${base}/draft`))) {
      const { method, url, body } = request.request;
      const file = url.split('/files/')[1];
      if (file && method === 'GET') request.flush(kept.get(file)!);
      else if (file) {
        kept.set(file, body as Blob);
        request.flush(null);
      } else {
        stored = method === 'PUT' ? { ...(body as typeof stored)!, revision: 'x' } : null;
        request.flush(stored);
      }
    }
  }

  function editor(fixture: ComponentFixture<StoryEditorPage>, http: HttpTestingController) {
    const page = fixture.nativeElement as HTMLElement;
    const find = <T extends HTMLElement>(selector: string) => page.querySelector<T>(selector)!;
    const button = (name: string) =>
      [...page.querySelectorAll('button')].find((b) => b.textContent.trim().startsWith(name))!;
    return {
      fixture,
      http,
      page,
      find,
      button,
      settle: (selector: string) =>
        vi.waitFor(() => {
          fixture.detectChanges();
          if (!page.querySelector(selector)) throw new Error(`${selector} isn’t there yet`);
        }),
      click(name: string) {
        button(name).click();
        fixture.detectChanges();
      },
      type(selector: string, value: string, event = 'input') {
        const field = find<HTMLInputElement>(selector);
        field.value = value;
        field.dispatchEvent(new Event(event));
        fixture.detectChanges();
      },
      scenes: () =>
        [...page.querySelectorAll('[data-testid=scenes] li')].map((item) =>
          item.textContent.replace(/\s+/g, ' ').trim()
        ),
      saved: async () => {
        await fixture.whenStable();
        void fixture.componentInstance.saveDraft();
        await vi.waitFor(() => {
          serve(http);
          fixture.detectChanges();
          expect(TestBed.inject(UnsavedChanges).any()).toBe(false);
        });
      },
    };
  }

  it('writes a story with a choice, packs it and uploads the build', async () => {
    const { settle, click, type, find, button, scenes, page, http, fixture, saved } =
      await render();
    await settle('[data-testid=story-start]');
    expect(page.textContent).toContain('Or start from an example');
    click('Start with an empty scene');
    await settle('#scene-title');
    expect(find<HTMLInputElement>('#story-title').value).toBe('The door');
    expect(button('Save version').disabled).toBe(true);

    type('#scene-title', 'Outside');
    type('#scene-text', 'A bell.\n\nA light.');
    expect(page.querySelector('[data-testid=story-check]')!.textContent).toContain(
      'Nothing is missing'
    );

    type('#scene-next', '?', 'change');
    const fields = page.querySelectorAll<HTMLInputElement>('app-story-scene input[id^=choice-]');
    type('#' + fields[0].id, 'Ring');
    type('#' + fields[1].id, 'Leave');
    for (const [i, title] of ['Inside', 'The road'].entries()) {
      if (i) button('1 Outside').click();
      fixture.detectChanges();
      const leads = page.querySelectorAll<HTMLSelectElement>('app-story-scene select[id^=leads-]');
      type('#' + leads[i].id, '+', 'change');
      type('#scene-title', title);
      type('#scene-text', 'The end.');
    }
    expect(scenes()).toEqual(['1 Outside', '2 Inside', '3 The road']);

    click('Save version');
    (await vi.waitFor(() => http.expectOne({ method: 'PUT', url: base + '/draft' }))).flush({
      revision: 'first',
    });
    await answer(http, '/sdk/ayrport-stories.zip', buffer(tools));
    const upload = await vi.waitFor(() => http.expectOne(`${base}/uploads`));
    const files = unzipSync(new Uint8Array(await (upload.request.body as File).arrayBuffer()));
    const story = JSON.parse(strFromU8(files['story.json'])) as Story;
    expect(story).toMatchObject({ id: 'the-door', title: 'The door', language: 'de' });
    expect(story.scenes[0].text).toEqual(['A bell.', 'A light.']);
    expect(story.scenes[0].choices!.map((choice) => [choice.label, choice.next])).toEqual([
      ['Ring', story.scenes[1].id],
      ['Leave', story.scenes[2].id],
    ]);

    vi.useFakeTimers({ toFake: ['setTimeout'] });
    upload.flush({ id: uploadId, status: 'Processing' });
    await vi.advanceTimersByTimeAsync(2000);
    http
      .expectOne(`${base}/uploads/${uploadId}`)
      .flush({ id: uploadId, status: 'Ready', releaseId: 'r-1' });
    await vi.advanceTimersByTimeAsync(0);
    vi.useRealTimers();
    await vi.waitFor(() => {
      serve(http);
      fixture.detectChanges();
      expect(page.querySelector('.notice-success')).not.toBeNull();
    });
    const links = [...page.querySelectorAll('.notice-success a')].map((a) =>
      a.getAttribute('href')
    );
    expect(links).toEqual([
      '/stories/g-1/read?preview=true&release=r-1&workspace=mine',
      '/w/mine/games/g-1?release=r-1#releases',
    ]);
    await saved();
    expect(find('[data-testid=draft-state]').textContent).toContain(
      'This is what your newest version has.'
    );
  });

  it('opens the latest build, and afterwards the draft with its changes', async () => {
    const first = await render([{ id: 'r-2' }, { id: 'r-1' }]);
    await answer(first.http, `${base}/releases/r-2/package`, build({}));
    await first.settle('#scene-title');
    expect(first.scenes()).toEqual(['1 door', '2 hall']);
    expect(first.find<HTMLInputElement>('#story-title').value).toBe('Built before');
    await first.saved();

    expect(stored).toBeNull();

    first.type('#scene-title', 'The gate');
    expect(TestBed.inject(UnsavedChanges).any()).toBe(true);
    await first.saved();
    // What the version has isn't sent again.
    expect(stored).toMatchObject({ releaseId: 'r-2', content: { files: {} }, files: [] });
    first.fixture.destroy();
    TestBed.resetTestingModule();

    // Another editor saved a version in the meantime.
    const again = await render([{ id: 'r-3' }, { id: 'r-2' }]);
    const theirs = build({ title: 'Theirs' });
    await answer(again.http, `${base}/releases/r-3/package`, theirs);
    await answer(again.http, `${base}/releases/r-2/package`, build({}));
    await again.settle('#scene-title');
    expect(again.scenes()).toEqual(['1 The gate', '2 hall']);
    expect(again.find('[data-testid=newer-version]')).not.toBeNull();
    again.click('Open it instead');
    again.click('Discard it');
    await answer(again.http, `${base}/releases/r-3/package`, theirs);
    await vi.waitFor(() => {
      again.fixture.detectChanges();
      expect(again.scenes()).toEqual(['1 door', '2 hall']);
    });
    await again.saved();
    expect(stored).toBeNull();
    expect(again.find('[data-testid=newer-version]')).toBeNull();
  });

  it('lets go of a draft that the newest version already has', async () => {
    const first = await render([{ id: 'r-1' }]);
    await answer(first.http, `${base}/releases/r-1/package`, build({}));
    await first.settle('#scene-title');
    first.type('#story-title', 'In a version since');
    await first.saved();
    expect(stored).not.toBeNull();
    first.fixture.destroy();
    TestBed.resetTestingModule();

    // The page was closed while that version was being checked.
    const again = await render([{ id: 'r-2' }, { id: 'r-1' }]);
    const story = { title: 'In a version since', scenes: writtenScenes };
    await answer(again.http, `${base}/releases/r-2/package`, build(story));
    await again.settle('#scene-title');
    expect(again.find('[data-testid=draft-state]').textContent).toContain('newest version has');
    await again.saved();
    expect(stored).toBeNull();
  });

  it('says that a hidden story takes no new version', async () => {
    const { settle, http, button, find } = await render([{ id: 'r-1' }], {
      ...game,
      isHidden: true,
    });
    await answer(http, `${base}/releases/r-1/package`, build({}));
    await settle('#scene-title');
    expect(find('[data-testid=hidden-notice]').textContent).toContain('no new version');
    expect(find('[data-testid=story-check]').textContent).not.toContain('Save a version');
    expect(button('Save version').disabled).toBe(true);
  });

  it('says why a build with a reader of its own can’t be opened', async () => {
    const { settle, http, page } = await render([{ id: 'r-1' }]);
    await answer(
      http,
      `${base}/releases/r-1/package`,
      buffer(zipSync({ 'index.html': strToU8('<p>Mine</p>') }))
    );
    await settle('[data-testid=story-start]');
    expect(page.textContent).toContain('The newest version has a reader of its own');
  });

  it('asks before opening a reduced copy and remembers its reader warning across draft reloads', async () => {
    const custom = build({}, { 'custom.js': strToU8('throw new Error("untrusted reader")') });
    const first = await render([{ id: 'custom' }]);
    await answer(first.http, base + '/releases/custom/package', custom);
    await first.settle('#story-copy-title');
    expect(first.find('#scene-title')).toBeNull();
    expect(first.page.textContent).toContain('The original version stays unchanged');
    expect(first.find('a[href$="#upload"]')).not.toBeNull();
    expect(first.find('a[href$="#releases"]')).not.toBeNull();
    await first.saved();
    expect(stored).toBeNull();
    first.click('Open a copy');
    await first.settle('#scene-title');
    expect(first.page.textContent).toContain('editing a copy with the standard reader');
    first.type('#story-title', 'Edited copy');
    await first.saved();
    expect(stored).toMatchObject({
      releaseId: 'custom',
      content: { story: { title: 'Edited copy' } },
    });
    first.fixture.destroy();
    TestBed.resetTestingModule();

    const next = await render([{ id: 'custom' }]);
    await answer(next.http, base + '/releases/custom/package', custom);
    await next.settle('#scene-title');
    expect(next.page.textContent).toContain('editing a copy with the standard reader');
    expect(next.find<HTMLInputElement>('#story-title').value).toBe('Edited copy');
    next.click('Discard the draft');
    next.click('Discard it');
    await answer(next.http, base + '/releases/custom/package', custom);
    await next.settle('#story-copy-title');
    next.click('Keep the draft');
    await next.settle('#scene-title');
    expect(next.find<HTMLInputElement>('#story-title').value).toBe('Edited copy');
    next.http.expectNone((request) => request.method !== 'GET');
  });

  it('keeps even a matching shared draft when a custom version is declined', async () => {
    const story = edit(openStory(new Uint8Array(build({ scenes: writtenScenes })))!.story);
    stored = { content: { story, files: {} }, releaseId: 'new', revision: 'keep' };
    const releases = [{ id: 'new' }, { id: 'custom' }];
    const { http, click, settle, page, saved } = await render(releases, game, 'custom');
    await answer(
      http,
      base + '/releases/custom/package',
      build({}, { 'index.html': strToU8('<p>Mine</p>') })
    );
    await settle('#story-copy-title');
    expect(page.textContent).toContain('discard the workspace’s unfinished changes');
    click('Keep the draft');
    http.expectOne(base).flush(game);
    http
      .expectOne(base + '/draft')
      .flush(stored, { headers: { 'X-Ayrport-Release-Revision': '1' } });
    (await vi.waitFor(() => http.expectOne(base + '/releases'))).flush(releases);
    await answer(http, base + '/releases/new/package', build(write(story)));
    await settle('#scene-title');
    await saved();
    expect(stored?.revision).toBe('keep');
  });

  it.each([{ paid: true }, { standalonePreviews: true }])(
    'lets a paid story approve standalone files while excerpt publishing is off (%o)',
    async (sale) => {
      const { http, settle, click, button, page, saved, fixture } = await render(
        [{ id: 'base' }],
        { ...game, ...sale },
        undefined,
        true,
        false
      );
      const excerpt = {
        slug: 'opening',
        title: 'Opening',
        scenes: ['door'],
        durationSeconds: 5,
        routeId: 'hall',
      };
      await answer(http, base + '/releases/base/package', build({ excerpts: [excerpt] }));
      await settle('#scene-title');
      expect(page.textContent).toContain('Excerpt publishing is turned off');
      expect(page.textContent).toContain('Sales require a published excerpt');
      expect(page.textContent).not.toContain('Excerpts tab');
      expect(page.querySelector('a[href$="#upload"]')).not.toBeNull();
      expect(button('Save version').disabled).toBe(true);
      click('Approve free scenes and files');
      expect(button('Save version').disabled).toBe(false);
      await saved();
      const card = fixture.debugElement.query(By.directive(StudioBuildUploadComponent))
        .componentInstance as StudioBuildUploadComponent;
      const making = card.make()!();
      await answer(http, '/sdk/ayrport-stories.zip', buffer(tools));
      const version = unzipSync(new Uint8Array(await (await making).arrayBuffer()));
      expect(version['excerpts/opening/index.html']).toBeDefined();
      expect(strFromU8(version['excerpts/opening/story.json'])).not.toContain('hall');
    }
  );

  it('keeps the optional Explore form hidden for free stories when excerpts are off', async () => {
    const { http, settle, find, button } = await render(
      [{ id: 'base' }],
      game,
      undefined,
      true,
      false
    );
    await answer(http, base + '/releases/base/package', build({}));
    await settle('#scene-title');
    expect(find('app-story-excerpts')).toBeNull();
    expect(button('Save version').disabled).toBe(false);
  });

  it.each([true, false])('has the writing tools in a scene only with authoring: %s', async (on) => {
    const { http, settle, page, find } = await render(
      [{ id: 'r' }],
      game,
      undefined,
      true,
      true,
      on ? {} : withoutAuthoring
    );
    const audio = 'audio/door.mp3';
    const scenes = [{ ...writtenScenes[0], audio }, writtenScenes[1]];
    await answer(
      http,
      `${base}/releases/r/package`,
      build({ scenes }, { [audio]: new Uint8Array([1]) })
    );
    await settle('#scene-text');
    expect(!!page.querySelector('app-studio-inspector')).toBe(on);
    expect(page.textContent.includes('Transcript and paragraph cues')).toBe(on);
    expect(find('#scene-captions')).toBeTruthy();
  });

  it('starts from an example', async () => {
    const { settle, click, http, find, page, saved } = await render();
    await settle('[data-testid=story-start]');
    click('Open the example');
    await answer(http, '/sdk/ayrport-stories.zip', buffer(tools));
    await settle('#scene-title');
    expect(find<HTMLInputElement>('#story-title').value).toBe('The door');
    expect(find<HTMLImageElement>('[data-testid=scene-picture]').src).toBe('blob:picture');
    expect(page.querySelector('[data-testid=tool-parts]')!.textContent).toContain(
      'This scene also has a passage to reveal'
    );
    click('Remove them');
    expect(page.querySelector('[data-testid=tool-parts]')).toBeNull();
    await saved();
  });

  it('lets an author remove unfinished takes after narration tools have been turned off', async () => {
    const story = edit(openStory(new Uint8Array(build({ scenes: writtenScenes })))!.story);
    story.scenes[0].narration = {
      takes: [
        {
          name: 'Rain',
          credit: 'My recording',
          consentAt: '2026-01-01',
          transcript: 'Rain.',
          path: 'takes/abc.bin',
        },
      ],
    };
    stored = { content: { story, files: {} }, releaseId: null, revision: 'draft' };
    const { settle, find, click, button, saved } = await render();
    await settle('#scene-title');
    expect(find('app-narration-editor')).toBeNull();
    expect(button('Save version').disabled).toBe(true);
    click('Remove narration takes');
    expect(button('Save version').disabled).toBe(false);
    await saved();
  });

  it('keeps transcript review required when removing cues from a rewritten audio scene', async () => {
    const { http, settle, type, click, button, saved } = await render([{ id: 'r' }]);
    const audio = 'audio/door.mp3';
    await answer(
      http,
      `${base}/releases/r/package`,
      build(
        { scenes: [{ ...writtenScenes[0], audio, paragraphCueSeconds: [0] }, writtenScenes[1]] },
        { [audio]: new Uint8Array([1]) }
      )
    );
    await settle('#scene-text');
    type('#scene-text', 'Light rain.');
    click('Remove them');
    expect(button('Save version').disabled).toBe(true);
    click('I checked the paragraph matches');
    expect(button('Save version').disabled).toBe(false);
    await saved();
  });

  it('adds a picture and asks what it shows', async () => {
    const { settle, click, type, find, page, fixture, saved } = await render();
    await settle('[data-testid=story-start]');
    click('Start with an empty scene');
    await settle('#scene-title');
    type('#scene-title', 'Outside');
    type('#scene-text', 'A bell.');

    const choose = async (name: string, type: string) => {
      const field = find<HTMLInputElement>('#scene-image');
      Object.defineProperty(field, 'files', {
        value: [new File(['<svg/>'], name, { type })],
        configurable: true,
      });
      field.dispatchEvent(new Event('change'));
      await fixture.whenStable();
      fixture.detectChanges();
    };
    await choose('notes.txt', 'text/plain');
    expect(page.querySelector('[role=alert]')!.textContent).toContain(
      'Choose a PNG, JPEG, WebP or SVG picture.'
    );
    await choose('Full Moon.svg', 'image/svg+xml');
    await settle('[data-testid=scene-picture]');
    const check = find('[data-testid=story-check]');
    expect(check.textContent).toContain('describe the picture');
    type('#scene-description', 'The moon over a gate.');
    expect(check.textContent).toContain('Nothing is missing');
    await saved();
    // It comes back from the workspace, also in another browser.
    const [[hash, picture]] = kept;
    expect(stored).toMatchObject({
      releaseId: null,
      content: { files: { 'art/full-moon.svg': hash } },
      files: [hash],
    });
    expect(await picture.text()).toBe('<svg/>');
    fixture.destroy();
    TestBed.resetTestingModule();
    const again = await render();
    await vi.waitFor(() => {
      serve(again.http);
      again.fixture.detectChanges();
      expect(again.find('[data-testid=scene-picture]')).not.toBeNull();
    });
    expect(again.scenes()).toEqual(['1 Outside']);
    expect(again.find('[data-testid=story-check]').textContent).toContain('Nothing is missing');
  });

  it('keeps the exact artwork sources in the draft until the picture changes', async () => {
    const { settle, click, fixture, saved, find } = await render();
    await settle('[data-testid=story-start]');
    click('Start with an empty scene');
    await settle('#scene-title');
    const sources = [crypto.randomUUID(), crypto.randomUUID()];
    const picture = new File(['<svg/>'], 'garden.svg', { type: 'image/svg+xml' });
    const place = (alt: string) =>
      fixture.debugElement.query(By.css('app-art-button')).triggerEventHandler('placed', {
        file: picture,
        alt,
        sources,
      });
    const draft = () => (stored!.content as { story: EditedStory }).story;
    place('Orchids');
    await settle('[data-testid=scene-picture]');
    await saved();
    expect(draft().scenes[0]).toMatchObject({ artSources: sources, description: 'Orchids' });
    expect(write(draft()).scenes[0]).not.toHaveProperty('artSources');
    const upload = find<HTMLInputElement>('#scene-image');
    vi.mocked(URL.createObjectURL).mockReturnValue('blob:replacement');
    const local = new File([picture], 'local.svg', { type: picture.type });
    Object.defineProperty(upload, 'files', { value: [local] });
    upload.dispatchEvent(new Event('change'));
    await settle('[data-testid=scene-picture][src="blob:replacement"]');
    await saved();
    expect(draft().scenes[0].artSources).toBeUndefined();
    place('Orchids again');
    await settle('[data-testid=scene-picture][alt="Orchids again"]');
    await saved();
    expect(draft().scenes[0].artSources).toEqual(sources);
    click('Remove the picture');
    await saved();
    expect(draft().scenes[0].artSources).toBeUndefined();
  });

  it('retains private picture sources when a version is saved and reopened', async () => {
    const first = await render([{ id: 'base' }]);
    await answer(first.http, base + '/releases/base/package', build({}));
    await first.settle('#scene-title');
    const source = crypto.randomUUID();
    first.fixture.debugElement.query(By.css('app-art-button')).triggerEventHandler('placed', {
      file: new File(['<svg/>'], 'rose.svg', { type: 'image/svg+xml' }),
      alt: 'Pink rose',
      sources: [source],
    });
    await first.settle('[data-testid=scene-picture]');
    await first.saved();
    const card = first.fixture.debugElement.query(By.directive(StudioBuildUploadComponent))
      .componentInstance as StudioBuildUploadComponent;
    const making = card.make()!();
    await answer(first.http, '/sdk/ayrport-stories.zip', buffer(tools));
    const file = await making;
    const zip = await file.arrayBuffer();
    const published = strFromU8(unzipSync(new Uint8Array(zip))['story.json']);
    expect(published).toContain('art/rose.svg');
    expect(published).not.toContain(source);
    card.accepted.emit({ id: 'upload', file });
    card.validated.emit({ id: 'upload', releaseId: 'new' } as GameUpload);
    await first.saved();
    const retained = {
      releaseId: 'new',
      content: {
        files: { 'art/rose.svg': expect.any(String) },
        story: {
          scenes: expect.arrayContaining([expect.objectContaining({ artSources: [source] })]),
        },
      },
    };
    expect(stored).toMatchObject(retained);
    first.fixture.destroy();
    TestBed.resetTestingModule();
    const next = await render([{ id: 'new' }, { id: 'base' }]);
    await answer(next.http, base + '/releases/new/package', zip);
    await answer(next.http, '/sdk/ayrport-stories.zip', buffer(tools));
    await vi.waitFor(() => {
      serve(next.http);
      next.fixture.detectChanges();
      expect(next.find('[data-testid=scene-picture]')).not.toBeNull();
    });
    next.type('#scene-title', 'After opening');
    await next.saved();
    expect(stored).toMatchObject(retained);
  });

  it('asks before a scene is deleted', async () => {
    const { settle, http, click, scenes, saved } = await render([{ id: 'r-1' }]);
    await answer(http, `${base}/releases/r-1/package`, build({}));
    await settle('#scene-title');
    click('Delete');
    expect(scenes()).toHaveLength(2);
    click('Delete the scene');
    expect(scenes()).toEqual(['1 hall']);
    await saved();
  });

  it('opens the chosen version by ID and saves against that version without promoting it', async () => {
    const { http, settle, find, type, saved } = await render(
      [{ id: 'new' }, { id: 'old' }],
      game,
      'old'
    );
    await answer(http, base + '/releases/old/package', build({ title: 'Chosen' }));
    await settle('#scene-title');
    expect(find<HTMLInputElement>('#story-title').value).toBe('Chosen');
    type('#story-title', 'Revisited');
    await saved();
    expect(stored).toMatchObject({ releaseId: 'old', content: { story: { title: 'Revisited' } } });
  });

  it('requires confirmation before replacing a shared draft with the selected version', async () => {
    stored = { content: { story: {} }, releaseId: null, revision: 'keep' };
    const { settle, click, http, find, saved } = await render([{ id: 'old' }], game, 'old');
    await answer(http, base + '/releases/old/package', build({ title: 'Chosen' }));
    await settle('app-confirm-dialog');
    http.expectNone((r) => r.method === 'DELETE');
    click('Replace shared draft');
    await settle('#scene-title');
    await saved();
    expect(find<HTMLInputElement>('#story-title').value).toBe('Chosen');
    expect(stored).toBeNull();
  });

  it('keeps the shared draft if a chosen release is missing', async () => {
    stored = { content: { story: {} }, releaseId: null, revision: 'keep' };
    const { settle, page, http } = await render([{ id: 'new' }], game, 'missing');
    await settle('app-load-error');
    expect(page.textContent).toContain('no longer available');
    http.expectNone((r) => r.method === 'DELETE');
    expect(stored?.revision).toBe('keep');
  });

  it('preserves draft artwork when a newer release has identical JSON but different bytes under the same path', async () => {
    const first = await render([{ id: 'base' }]);
    await answer(first.http, base + '/releases/base/package', build({}));
    await first.settle('#scene-title');
    first.type('#story-title', 'Same text');
    await first.saved();
    const content = stored!.content as {
      story: EditedStory;
      files: Record<string, string>;
    };
    const path = 'art/moon.svg';
    const mine = new Blob(['mine']);
    const hash = await sha256(mine);
    content.story.scenes[0].image = path;
    content.files[path] = hash;
    kept.set(hash, mine);
    first.fixture.destroy();
    TestBed.resetTestingModule();
    const again = await render([{ id: 'new' }, { id: 'base' }]);
    const newer = build(write(content.story), { [path]: strToU8('theirs') });
    await answer(again.http, base + '/releases/new/package', newer);
    await answer(again.http, base + '/releases/base/package', build({}));
    await vi.waitFor(() => {
      serve(again.http);
      again.fixture.detectChanges();
      expect(again.find('[data-testid=newer-version]')).not.toBeNull();
    });
    await again.saved();
    expect(stored).toMatchObject({ content: { files: { [path]: hash } } });
  });

  it('binds cleanup to one upload and keeps changes made while the ZIP was processing', async () => {
    const { fixture, http, settle, type, saved } = await render([{ id: 'base' }]);
    await answer(http, base + '/releases/base/package', build({}));
    await settle('#scene-title');
    type('#story-title', 'Pack this');
    await saved();
    const card = fixture.debugElement.query(By.directive(StudioBuildUploadComponent))
      .componentInstance as StudioBuildUploadComponent;
    const made = card.make()!();
    await answer(http, '/sdk/ayrport-stories.zip', buffer(tools));
    card.accepted.emit({ file: await made, id: 'mine' });
    type('#story-title', 'Later typing');
    card.validated.emit({ id: 'other', releaseId: 'unrelated' } as GameUpload);
    await saved();
    expect(stored).toMatchObject({
      releaseId: 'base',
      content: { story: { title: 'Later typing' } },
    });

    card.validated.emit({ id: 'mine', releaseId: 'built' } as GameUpload);
    await saved();
    expect(stored).toMatchObject({
      releaseId: 'built',
      content: { story: { title: 'Later typing' } },
    });
  });

  it.each([true, false])(
    'keeps writing without an accessible base or publishing rights (hidden=%s)',
    async (hidden) => {
      const first = await render([{ id: 'base' }]);
      await answer(first.http, base + '/releases/base/package', build({}));
      await first.settle('#scene-title');
      first.type('#story-title', 'Private');
      await first.saved();
      first.fixture.destroy();
      TestBed.resetTestingModule();
      const again = await render(
        [{ id: 'base' }],
        { ...game, isHidden: hidden },
        undefined,
        hidden
      );
      (await vi.waitFor(() => again.http.expectOne(base + '/releases/base/package'))).flush(null, {
        status: 403,
        statusText: 'Forbidden',
      });
      await again.settle('#scene-title');
      expect(again.find<HTMLInputElement>('#story-title').value).toBe('Private');
      expect(again.find('app-studio-build-upload')).toBeNull();
      expect(again.button('Save version').disabled).toBe(true);
      again.type('#scene-title', 'Still writing');
      await again.saved();
      expect(stored).toMatchObject({
        releaseId: 'base',
        content: { story: { scenes: [{ title: 'Still writing' }, { title: 'hall' }] } },
      });
    }
  );

  it('does not build a ZIP when the preflight draft write conflicts', async () => {
    const { http, settle, type, click } = await render([{ id: 'base' }]);
    await answer(http, base + '/releases/base/package', build({}));
    await settle('#scene-title');
    type('#story-title', 'Mine');
    click('Save version');
    (await vi.waitFor(() => http.expectOne(base + '/draft'))).flush(
      { code: 'draft-conflict' },
      { status: 409, statusText: 'Conflict' }
    );
    await settle('[data-testid=draft-conflict]');
    http.expectNone('/sdk/ayrport-stories.zip');
    http.expectNone(base + '/uploads');
  });

  it('keeps the local story and shows no success when draft cleanup conflicts', async () => {
    const { fixture, http, settle, type, saved, find } = await render([{ id: 'base' }]);
    await answer(http, base + '/releases/base/package', build({}));
    await settle('#scene-title');
    type('#story-title', 'Mine');
    await saved();
    const card = fixture.debugElement.query(By.directive(StudioBuildUploadComponent))
      .componentInstance as StudioBuildUploadComponent;
    const made = card.make()!();
    await answer(http, '/sdk/ayrport-stories.zip', buffer(tools));
    card.accepted.emit({ file: await made, id: 'mine' });
    card.validated.emit({ id: 'mine', releaseId: 'built' } as GameUpload);
    (await vi.waitFor(() => http.expectOne(base + '/draft?revision=x'))).flush(
      { code: 'draft-conflict' },
      { status: 409, statusText: 'Conflict' }
    );
    await settle('[data-testid=draft-conflict]');
    expect(find<HTMLInputElement>('#story-title').value).toBe('Mine');
    expect(find('.notice-success')).toBeNull();
  });
});
