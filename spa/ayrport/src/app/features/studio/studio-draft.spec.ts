import { readFileSync } from 'node:fs';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { type TestInstance, provideTestInstance, withoutAuthoring } from '@/core/instance.testing';
import { testWorkspace } from '@/core/workspaces/workspace.testing';
import { StudioDraftComponent } from './studio-draft';
import { isProject } from '../artifact/project';
import { blankProject } from '../artifact/starter';
import { StudioStart } from './studio-start';

function render(artifactStudioEnabled = true, customization: TestInstance['customization'] = {}) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideStubAuth(new StubAuthProvider().signIn()),
      provideTestInstance({ artifactStudioEnabled, customization }),
    ],
  });
  const fixture = TestBed.createComponent(StudioDraftComponent);
  fixture.componentRef.setInput('workspace', testWorkspace({ id: 'ws_1' }));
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
      // Let NgForm register the field before dispatching its first input.
      await fixture.whenStable();
      fixture.detectChanges();
      const field = element.querySelector<HTMLInputElement>(query)!;
      field.value = value;
      field.dispatchEvent(new Event('input'));
      await settle();
    },
  };
}

describe('Studio creation', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('creates one editable, independent project and retries the same title after an error', async () => {
    const { click, fill, request, settle, navigate } = render();
    await fill('#game-title', 'Night walk');
    await click('Create draft');
    const first = request();
    const key = first.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    expect(first.request.body).toEqual({
      title: 'Night walk',
      kind: 'game',
      initialDraft: blankProject(),
    });
    expect(isProject(first.request.body.initialDraft)).toBe(true);
    first.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    await click('Create draft');
    const again = request();
    expect(again.request.headers.get('Idempotency-Key')).toBe(key);
    again.flush({ id: 'new' });
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'new', 'edit']);
  });

  it('keeps even the first line of an idea off the wire and out of the title', async () => {
    const { click, fill, title, navigate, request, settle } = render();
    await click('My idea');
    await fill('#local-idea', 'A night flight. Private notes');
    expect(title.value).toBe('');
    await fill('#game-title', 'Clouds');
    await click('Create draft');
    const post = request();
    expect(post.request.body).toEqual({
      kind: 'game',
      title: 'Clouds',
      initialDraft: blankProject(),
    });
    post.flush({ id: 'p' });
    await settle();
    const [path, extras] = navigate.mock.calls[0];
    expect(path).toEqual(['/w', 'arcade', 'games', 'p', 'edit']);
    expect(extras?.state).toBeUndefined();
    const info = extras!.info as StudioStart;
    expect(info.takeBrief('other', 'p')).toBe('');
    const author = TestBed.inject(AuthService).userId();
    expect(info.takeBrief(author, 'p')).toBe('A night flight. Private notes');
    expect(info.takeBrief(author, 'p')).toBe('');
  });

  it('starts from the pinned files of The Last Ferry', async () => {
    const { click, title, http, request, settle, navigate } = render();
    await click('The Last Ferry');
    expect(title.value).toBe('The Last Ferry');
    await click('Create draft');
    for (const path of ['index.html', 'main.js', 'ayrport-game.json']) {
      const bytes = readFileSync('../../examples/artifacts/the-last-ferry/' + path);
      http.expectOne('/examples/the-last-ferry/' + path).flush(Uint8Array.from(bytes).buffer);
    }
    const post = await vi.waitFor(() => request());
    expect(isProject(post.request.body.initialDraft)).toBe(true);
    expect(post.request.body.initialDraft.starter).toBe('the-last-ferry@1');
    post.flush({ id: 'ferry' });
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'ferry', 'edit']);
  });

  it('keeps external publishing available without exposing authoring tools', async () => {
    const { element, fill, click, request, settle, navigate } = render(false, withoutAuthoring);
    expect(element.textContent).not.toMatch(/The Last Ferry|Start blank|My idea/);
    await fill('#game-title', 'Paper sky');
    await click('Create draft');
    const post = request();
    expect(post.request.body).toEqual({ title: 'Paper sky', kind: 'game' });
    post.flush({ id: 'external' });
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'games', 'external']);
  });

  it('brings the ZIP to the new title without uploading it or storing it in history', async () => {
    const { click, element, navigate, request, settle } = render(false, withoutAuthoring);
    await click('Upload ZIP');
    expect(element.textContent).toContain('version 3 ayrport-game.json');
    const field = element.querySelector<HTMLInputElement>('input[type=file]')!;
    const zip = new File(['bytes'], 'Example.zip');
    Object.defineProperty(field, 'files', { value: [zip] });
    field.dispatchEvent(new Event('change'));
    await settle();
    await click('Create draft');
    const post = request();
    expect(post.request.body).toEqual({ kind: 'game', title: 'Example' });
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
