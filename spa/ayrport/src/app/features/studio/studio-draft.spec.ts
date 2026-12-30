import { readFileSync } from 'node:fs';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { type TestInstance, provideTestInstance, withoutAuthoring } from '@/core/instance.testing';
import { testWorkspace } from '@/core/workspaces/workspace.testing';
import { starter } from '../game-designer/project';
import { problems } from '../story-editor/story';
import { StudioDraftComponent } from './studio-draft';
import { StudioInspector } from './studio-inspector';
import { StudioStart } from './studio-start';
import { examples, starterDraft, STARTERS } from './studio-starters';

function render(projectsEnabled = false, customization: TestInstance['customization'] = {}) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideStubAuth(new StubAuthProvider().signIn()),
      provideTestInstance({ projectsEnabled, customization }),
    ],
  });
  const fixture = TestBed.createComponent(StudioDraftComponent);
  fixture.componentRef.setInput('workspace', testWorkspace({ id: 'ws_1' }));
  fixture.componentRef.setInput('kinds', ['story', 'poem', 'game']);
  fixture.detectChanges();
  const element: HTMLElement = fixture.nativeElement;
  const http = TestBed.inject(HttpTestingController);
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
  };
  return {
    element,
    http,
    navigate,
    settle,
    request: () => http.expectOne({ method: 'POST', url: '/api/workspaces/ws_1/games' }),
    title: element.querySelector<HTMLInputElement>('#game-title')!,
    click: async (name: string) => {
      [...element.querySelectorAll('button')].find((b) => b.textContent.includes(name))!.click();
      fixture.detectChanges();
      await vi.dynamicImportSettled();
      await settle();
    },
    fill: async (query: string, value: string) => {
      const field = element.querySelector<HTMLInputElement>(query)!;
      field.value = value;
      field.dispatchEvent(new Event('input'));
      await settle();
    },
  };
}

describe('Studio starter catalog', () => {
  it('validates both story templates, keeps copies independent and retires one revision at a time', () => {
    for (const item of STARTERS) {
      expect(item.license).toBe('Apache-2.0');
      expect(item.assets).toEqual([]);
      const draft = starterDraft(item, 'New title');
      if ('story' in draft) {
        expect(problems(draft.story, new Set())).toEqual([]);
        expect(draft.story.title).toBe('New title');
        draft.story.scenes[0].text = 'Changed';
      } else {
        expect(draft.edition.text).toBe(readFileSync('../../' + item.source, 'utf8').trimEnd());
        expect(draft.edition.text).toContain('\n    pears.\n\n');
      }
    }
    const retired = STARTERS.map((item, i) => ({ ...item, enabled: i !== 0 }));
    expect(examples('story', '', retired).map((item) => item.title)).toEqual(['Last Collection']);
    expect(JSON.stringify(examples('story'))).not.toContain('Changed');
  });
});

describe('Studio creation', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('asks only for a kind and a title when the authoring tools are off', async () => {
    const { click, fill, element, request, settle, navigate } = render(false, withoutAuthoring);
    for (const kind of ['story', 'poem', 'game']) {
      await click(kind);
      expect(element.querySelector('[aria-label="Starting point"]')).toBeNull();
      expect(element.querySelector('a')).toBeNull();
    }
    await click('poem');
    await fill('#game-title', 'Tide');
    await click('Create draft');
    const create = request();
    expect(create.request.body).toEqual({ title: 'Tide', kind: 'poem' });
    create.flush({ id: 'new', kind: 'poem' });
    await settle();
    expect(navigate).toHaveBeenCalledOnce();
  });

  it('still creates blank games without projects enabled', async () => {
    const { click, fill, element, request, settle, navigate } = render();
    await click('game');
    expect(element.textContent).not.toContain('Build in Studio');
    await fill('#game-title', 'Sunset');
    await click('Create draft');
    const create = request();
    expect(create.request.body).toEqual({ title: 'Sunset', kind: 'game' });
    create.flush({ id: 'game-1' });
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'game-1']);
  });

  it('creates a shared Lantern draft by default when building in Studio', async () => {
    const { click, element, title, request, settle, navigate } = render(true);
    await click('game');
    expect(element.textContent).toContain('Upload ZIP');
    await click('Build in Studio');
    expect(title.value).toBe('Lantern Run');
    await click('Create draft');
    const create = request();
    expect(create.request.body).toEqual({
      title: 'Lantern Run',
      kind: 'game',
      initialDraft: starter('lantern-v1'),
    });
    create.flush({ id: 'game-1' });
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'game-1', 'design']);
  });

  it('retries the same downhill project and custom title without a URL hint', async () => {
    const { click, fill, title, request, settle, navigate } = render(true);
    await click('game');
    await click('Build in Studio');
    await click('Ember Pass');
    expect(title.value).toBe('Ember Pass');
    await fill('#game-title', 'Snow line');
    await click('Lantern Run');
    await click('Ember Pass');
    await click('Create draft');
    const create = request();
    const key = create.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    expect(create.request.body).toEqual({
      title: 'Snow line',
      kind: 'game',
      initialDraft: starter('ember-v1'),
    });
    create.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(navigate).not.toHaveBeenCalled();
    await click('Create draft');
    const retry = request();
    expect(retry.request.headers.get('Idempotency-Key')).toBe(key);
    expect(retry.request.body).toEqual(create.request.body);
    retry.flush({ id: 'game-2' });
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'game-2', 'design']);
  });

  it('previews locally, sends one complete story and reuses the key after a lost response', async () => {
    const { click, fill, element, http, title, navigate, request, settle } = render();
    await click('Use an example');
    await fill('input[type="search"]', 'flooded');
    expect(element.textContent).not.toContain('Last Collection');
    await click('The Sounding Line');
    expect(element.textContent).toContain('Give your name');
    expect(title.value).toBe('The Sounding Line');
    http.expectNone(() => true);
    await click('Use this example');
    const first = request();
    const key = first.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    expect(first.request.body.initialDraft.story.scenes).toHaveLength(6);
    first.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    await click('Use this example');
    const again = request();
    expect(again.request.headers.get('Idempotency-Key')).toBe(key);
    again.flush({ id: 'g-1' });
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'g-1', 'write']);
  });

  it('keeps the brief off the wire and retains a hand-edited title', async () => {
    const { click, fill, title, navigate, request, settle } = render();
    await click('poem');
    await click('Describe an idea');
    await fill('#local-idea', 'A night flight. Private notes');
    expect(title.value).toBe('A night flight');
    await fill('#game-title', 'Clouds');
    await fill('#local-idea', 'Private notes');
    await click('Create draft');
    const post = request();
    expect(post.request.body).toEqual({ kind: 'poem', title: 'Clouds' });
    post.flush({ id: 'p' });
    await settle();
    const [path, extras] = navigate.mock.calls[0];
    expect(path).toEqual(['/w', 'arcade', 'games', 'p']);
    expect(extras?.state).toBeUndefined();
    const info = extras!.info as StudioStart;
    expect(info.takeBrief('other', 'p')).toBe('');
    expect(info.takeBrief(TestBed.inject(AuthService).userId(), 'p')).toBe('Private notes');
  });

  it('checks poem size and previews UTF-8 as plain text, keeping indentation on creation', async () => {
    const { click, element, request, settle } = render();
    await click('poem');
    await click('Import text');
    const input = element.querySelector<HTMLInputElement>('input[type=file]')!;
    const load = async (file: File) => {
      Object.defineProperty(input, 'files', { value: [file], configurable: true });
      input.dispatchEvent(new Event('change'));
      await settle();
    };
    await load(new File(['a'.repeat(65537)], 'Too long.txt'));
    expect(element.querySelector('[role=alert]')?.textContent).toContain('64 KiB');
    const text = '  <strong>sky</strong>\n\nسلام';
    const file = new File([text], 'Sky.txt');
    Object.defineProperty(file, 'arrayBuffer', {
      value: async () => new TextEncoder().encode(text).buffer,
    });
    await load(file);
    expect(element.querySelector('p[dir=auto]')?.textContent.trimEnd()).toContain(text);
    expect(element.querySelector('p[dir=auto] strong')).toBeNull();
    await click('Create draft');
    const post = request();
    expect(post.request.body.initialDraft).toEqual({ edition: { text }, pictures: {} });
    post.flush({ id: 'new-poem' });
    await settle();
  });

  it('brings the ZIP to the new title without uploading it or storing it in history', async () => {
    const { click, element, navigate, request, settle } = render();
    await click('Upload ZIP');
    const field = element.querySelector<HTMLInputElement>('input[type=file]')!;
    const zip = new File(['bytes'], 'Example.zip');
    Object.defineProperty(field, 'files', { value: [zip] });
    field.dispatchEvent(new Event('change'));
    await settle();
    await click('Create draft');
    const post = request();
    expect(post.request.body).toEqual({ kind: 'story', title: 'Example' });
    post.flush({ id: 'new' });
    await settle();
    const [, extras] = navigate.mock.calls[0];
    expect(extras?.fragment).toBe('upload');
    expect(extras?.state).toBeUndefined();
    const info = extras!.info as StudioStart;
    const author = TestBed.inject(AuthService).userId();
    expect(info.takeZip(author, '/games/other')).toBeNull();
    expect(info.takeZip(author, '/games/new')).toBe(zip);
    expect(info.takeZip(author, '/games/new')).toBeNull();
  });
});

describe('Studio inspector', () => {
  it('previews only a selected passage and returns to that selection with connectors off', () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideTestInstance({ customization: { features: { connectors: false } } }),
      ],
    });
    const fixture = TestBed.createComponent(StudioInspector);
    const field = document.createElement('textarea');
    document.body.appendChild(field);
    field.value = 'One\n\n<two>\nThree';
    field.setSelectionRange(5, 10, 'backward');
    fixture.componentRef.setInput('field', field);
    fixture.componentRef.setInput('label', 'Poem');
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    expect(element.textContent).not.toContain('Ask');
    element.querySelector<HTMLButtonElement>('[aria-haspopup]')!.click();
    fixture.detectChanges();
    expect(element.querySelector('.dialog-body')?.textContent.trim()).toBe('<two>');
    element.querySelector<HTMLButtonElement>('.dialog-footer button')!.click();
    fixture.detectChanges();
    expect(document.activeElement).toBe(field);
    expect([field.selectionStart, field.selectionEnd, field.selectionDirection]).toEqual([
      5,
      10,
      'backward',
    ]);
    field.remove();
  });
});
