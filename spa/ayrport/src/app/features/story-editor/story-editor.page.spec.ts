import { readFileSync } from 'node:fs';
import { HttpClient } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { UPLOAD_HTTP } from '@jagveerllc/platform/http';
import { StubAuthProvider, provideStubAuth, provideTestApi } from '@jagveerllc/platform/testing';
import { UnsavedChanges } from '@jagveerllc/platform/ui';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { strFromU8, strToU8, unzipSync, zipSync } from 'fflate';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import type { Story } from './story';
import { StoryEditorPage } from './story-editor.page';

const base = '/api/workspaces/ws_1/games/g-1';
const uploadId = '0f0e0d0c-0b0a-4909-8807-060504030201';
const game = {
  id: 'g-1',
  kind: 'story',
  slug: 'the-door',
  title: 'The door',
  isHidden: false,
  story: { language: 'de' },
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
const build = (story: Partial<Story>) =>
  buffer(
    zipSync({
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

/** Answers a request that is made a few steps later. */
const answer = async (http: HttpTestingController, url: string, body: ArrayBuffer) =>
  (await vi.waitFor(() => http.expectOne(url))).flush(body);

describe('StoryEditorPage', () => {
  beforeEach(() => {
    vi.stubGlobal('indexedDB', new IDBFactory());
    vi.stubGlobal('IDBKeyRange', IDBKeyRange);
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:picture');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
  });
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    sessionStorage.clear();
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  async function render(releases: { id: string }[] = [], loaded: object = game) {
    TestBed.configureTestingModule({
      imports: [StoryEditorPage],
      providers: [
        provideRouter([]),
        provideTestApi({ workspaces: () => TestBed.inject(WorkspaceService) }),
        { provide: UPLOAD_HTTP, useExisting: HttpClient },
        provideTestInstance({ kinds: ['game', 'story'], storyExcerpts: true }),
        provideStubAuth(new StubAuthProvider().signIn()),
        provideTestWorkspaces([testWorkspace({ id: 'ws_1', slug: 'mine', role: 'Owner' })]),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ gameId: 'g-1' }) } },
        },
      ],
    });
    const fixture = TestBed.createComponent(StoryEditorPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(base).flush(loaded);
    http.expectOne(`${base}/releases`).flush(releases);
    return editor(fixture, http);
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
      saved: () =>
        vi.waitFor(() => {
          fixture.detectChanges();
          expect(TestBed.inject(UnsavedChanges).any()).toBe(false);
        }),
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
    expect(button('Make a build').disabled).toBe(true);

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

    click('Make a build');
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
    await settle('.notice-success');
    const links = [...page.querySelectorAll('.notice-success a')].map((a) =>
      a.getAttribute('href')
    );
    expect(links).toEqual([
      '/stories/g-1/read?preview=true&release=r-1&workspace=mine',
      '/w/mine/games/g-1?release=r-1#releases',
    ]);
    await saved();
    expect(find('[data-testid=draft-state]').textContent).toContain('This is what the build has.');
  });

  it('opens the latest build, and afterwards the draft with its changes', async () => {
    const first = await render([{ id: 'r-2' }, { id: 'r-1' }]);
    await answer(first.http, `${base}/releases/r-2/package`, build({}));
    await first.settle('#scene-title');
    expect(first.scenes()).toEqual(['1 door', '2 hall']);
    expect(first.find<HTMLInputElement>('#story-title').value).toBe('Built before');
    await first.saved();

    first.type('#scene-title', 'The gate');
    expect(TestBed.inject(UnsavedChanges).any()).toBe(true);
    await first.saved();
    first.fixture.destroy();
    TestBed.resetTestingModule();

    // Another editor made a build in the meantime.
    const again = await render([{ id: 'r-3' }, { id: 'r-2' }]);
    await again.settle('#scene-title');
    expect(again.scenes()).toEqual(['1 The gate', '2 hall']);
    expect(again.find('[data-testid=newer-build]')).not.toBeNull();
    again.click('Open it instead');
    await answer(again.http, `${base}/releases/r-3/package`, build({ title: 'Theirs' }));
    await vi.waitFor(() => {
      again.fixture.detectChanges();
      expect(again.scenes()).toEqual(['1 door', '2 hall']);
    });
    await again.saved();
    await vi.waitFor(() => {
      again.fixture.detectChanges();
      expect(again.find('[data-testid=newer-build]')).toBeNull();
    });
  });

  it('says that a hidden story takes no new build', async () => {
    const { settle, http, button, find } = await render([{ id: 'r-1' }], {
      ...game,
      isHidden: true,
    });
    await answer(http, `${base}/releases/r-1/package`, build({}));
    await settle('#scene-title');
    expect(find('[data-testid=hidden-notice]').textContent).toContain('no new build');
    expect(find('[data-testid=story-check]').textContent).not.toContain('Make a build');
    expect(button('Make a build').disabled).toBe(true);
  });

  it('says why a build with a reader of its own can’t be opened', async () => {
    const { settle, http, page } = await render([{ id: 'r-1' }]);
    await answer(
      http,
      `${base}/releases/r-1/package`,
      buffer(zipSync({ 'index.html': strToU8('<p>Mine</p>') }))
    );
    await settle('[data-testid=story-start]');
    expect(page.textContent).toContain('The latest build has a reader of its own');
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

  it('offers no excerpts of a mature story', async () => {
    const mature = { ...game, suitability: 'mature' };
    const { settle, click, page, saved } = await render([], mature);
    await settle('[data-testid=story-start]');
    click('Start with an empty scene');
    await settle('#scene-title');
    expect(page.querySelector('app-story-excerpts')).toBeNull();
    await saved();
  });
});
