import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Router, provideRouter } from '@angular/router';
import { MyProfile, type ProfileSummary } from '@jagveerllc/platform/profiles';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { type TestInstance, provideTestInstance, withoutAuthoring } from '@/core/instance.testing';
import type { Workspace } from '@/api/types';
import { testWorkspace } from '@/core/workspaces/workspace.testing';
import { StudioDraftComponent } from './studio-draft';
import { type ArtifactProject, isProject } from '../artifact/project';
import { Packer } from '../artifact/packer';
import * as packing from '../artifact/packing';
import { OpenedWork } from '../artifact/project-session';
import { StudioBuildUploadComponent } from './studio-build-upload';
import type { WorkUpload } from './uploads';

/** The packer without a worker, which jsdom doesn't have. */
const packer = {
  run: (job: keyof typeof packing, ...args: never[]) =>
    (packing[job] as (...args: never[]) => Promise<unknown>)(...args),
};

function render(
  authoring = true,
  workspace: Partial<Omit<Workspace, 'entitlements'>> = {},
  me: Partial<ProfileSummary> | null = { handle: 'ada', name: 'Ada L.' },
  aiModels?: TestInstance['aiModels']
) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideStubAuth(new StubAuthProvider().signIn()),
      { provide: Packer, useValue: packer },
      {
        provide: MyProfile,
        useValue: { profile: signal<ProfileSummary | null>(me as ProfileSummary | null) },
      },
      provideTestInstance({
        artifactStudioEnabled: authoring,
        customization: authoring ? {} : withoutAuthoring,
        aiModels,
      }),
    ],
  });
  const fixture = TestBed.createComponent(StudioDraftComponent);
  fixture.componentRef.setInput('workspace', testWorkspace({ id: 'ws_1', ...workspace }));
  fixture.detectChanges();
  const element: HTMLElement = fixture.nativeElement;
  const http = TestBed.inject(HttpTestingController);
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
  };
  return {
    fixture,
    element,
    http,
    navigate,
    settle,
    choose: async (query: string, ...files: File[]) => {
      const field = element.querySelector<HTMLInputElement>(query)!;
      Object.defineProperty(field, 'files', { value: files, configurable: true });
      field.dispatchEvent(new Event('change'));
      await settle();
    },
    request: () => http.expectOne({ method: 'POST', url: '/api/workspaces/ws_1/works' }),
    title: element.querySelector<HTMLInputElement>('#work-title')!,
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

const textIn = ({ files }: ArtifactProject, path: string) =>
  (files.find((file) => file.path === path) as { text: string }).text;

describe('Studio creation', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    TestBed.inject(HttpTestingController).verify();
  });

  it('makes one title of a blank page, and sends the same request again after an error', async () => {
    const { click, fill, request, settle, navigate } = render();
    await fill('#work-title', 'Night walk');
    await click('Create draft');
    const first = request();
    const key = first.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    expect(first.request.body.title).toBe('Night walk');
    expect(isProject(first.request.body.initialDraft)).toBe(true);
    first.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    await click('Create draft');
    const again = request();
    expect(again.request.headers.get('Idempotency-Key')).toBe(key);
    expect(again.request.body).toEqual(first.request.body);
    again.flush({ id: 'new' });
    await settle();
    const [path, extras] = navigate.mock.calls[0];
    expect(path).toEqual(['/w', 'arcade', 'works', 'new']);
    expect(extras!.info).toBeInstanceOf(OpenedWork);
  });

  it('starts with an idea where there is an AI model, and says what the plan costs', async () => {
    const { click, element, fill, request, settle, navigate } = render(true, {}, undefined, [
      { id: 'plain', name: 'Plain', usageMultiplier: 1, default: true },
    ]);
    expect(element.querySelector('#work-title')).toBeNull();
    expect(element.textContent).toContain('The plan never costs more than 6¢.');
    const idea = 'A quiz about the birds in my garden, with a picture of each.';
    await fill('#work-idea', ` ${idea} `);
    await click('Plan it, about 2¢');
    const post = request();
    // The plan gives it a name of its own.
    expect(post.request.body.title).toBe('A quiz about the birds in…');
    const { files } = post.request.body.initialDraft as ArtifactProject;
    expect(files.map(({ path }) => path)).toEqual(['ayr.json']);
    post.flush({ id: 'new' });
    await settle();
    expect(navigate.mock.calls[0][1]!.info).toMatchObject({ idea });
  });

  it('names its maker in the file: the Team, or whom everybody sees in a Personal workspace', async () => {
    const maker = async (...given: Parameters<typeof render>) => {
      TestBed.resetTestingModule();
      const { click, fill, request, settle } = render(...given);
      await fill('#work-title', 'A <script> & more');
      await click('Create draft');
      const post = request();
      const draft = post.request.body.initialDraft as ArtifactProject;
      expect(textIn(draft, 'index.html')).toContain('<title>A &#60;script&#62; &#38; more</title>');
      const contents = JSON.parse(textIn(draft, 'ayr.json'));
      expect(contents).toMatchObject({ format: '1.0', title: 'A <script> & more', language: 'en' });
      expect(contents.content).toEqual({ audience: 'unknown', notes: [] });
      post.flush({ id: 'p' });
      await settle();
      return contents.creators;
    };
    expect(await maker(true, { kind: 'Team', name: 'Paper Moon' })).toEqual([
      { name: 'Paper Moon' },
    ]);
    expect(await maker(true, { kind: 'Personal', name: 'My workspace' })).toEqual([
      { name: 'Ada L.' },
    ]);
  });

  it('starts from a template with the title and the maker in its files', async () => {
    const { zipSync, strToU8 } = await import('fflate');
    const template = zipSync({
      'ayr.json': strToU8(
        JSON.stringify({
          title: 'The title of the work',
          creators: [{ name: 'The name of its maker' }],
          entry: 'index.html',
        })
      ),
      'index.html': strToU8('<h1>The title of the work</h1>'),
    });
    const load = vi.fn(async () => new Response(template as BodyInit));
    vi.stubGlobal('fetch', load);
    const { click, element, fill, request, settle } = render();
    [...element.querySelectorAll<HTMLElement>('label')]
      .find((label) => label.textContent.includes('Poem'))!
      .click();
    await fill('#work-title', 'Tides & "sand"');
    await click('Create draft');
    await settle();
    expect(load).toHaveBeenCalledWith('/templates/poem.zip');
    const post = await vi.waitFor(request);
    const draft = post.request.body.initialDraft as ArtifactProject;
    expect(JSON.parse(textIn(draft, 'ayr.json'))).toMatchObject({
      title: 'Tides & "sand"',
      creators: [{ name: 'Arcade' }],
    });
    expect(textIn(draft, 'index.html')).toBe('<h1>Tides &#38; &#34;sand&#34;</h1>');
    post.flush({ id: 'p' });
    await settle();
  });

  it('starts from files: sends their texts and hands the rest to the page of the title', async () => {
    const { click, choose, request, settle, navigate } = render();
    await click('From files');
    const file = (path: string, content: BlobPart) =>
      Object.defineProperty(new File([content], path.split('/').pop()!), 'webkitRelativePath', {
        value: path,
      });
    await choose(
      'input[webkitdirectory]',
      file('waves/index.html', '<img src="sea.png">'),
      file('waves/sea.png', new Uint8Array([137, 80, 0])),
      file('waves/.DS_Store', 'x')
    );
    const post = await vi.waitFor(request);
    expect(post.request.body.title).toBe('waves');
    const { files } = post.request.body.initialDraft as ArtifactProject;
    expect(files.map(({ path }) => path).sort()).toEqual(['ayr.json', 'index.html']);
    post.flush({ id: 'p' });
    await settle();
    const { opened } = navigate.mock.calls[0][1]!.info as OpenedWork;
    expect(opened.project.files.map(({ path }) => path)).toContain('sea.png');
    expect(opened.attachments.size).toBe(1);
    expect(opened.leftOut).toEqual(['.DS_Store']);
  });

  it('says what is wrong with a file before a title is made of it', async () => {
    const { click, choose, element, settle } = render();
    await click('From files');
    await choose('input[accept=".ayr"]', new File(['no ZIP'], 'game.ayr'));
    await vi.waitFor(async () => {
      await settle();
      expect(element.querySelector('[role="alert"]')?.textContent).toContain('can’t be opened');
    });
    await choose('input[accept=".ayr"]', new File(['x'], 'game.zip'));
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('Choose an .ayr file');
  });

  it('opens the title that a finished file became, or already belonged to', async () => {
    const { click, element, fixture, navigate, settle } = render();
    await click('Upload a finished file');
    expect(element.querySelector('#work-title')).toBeNull();
    const upload = fixture.debugElement.query(By.directive(StudioBuildUploadComponent))
      .componentInstance as StudioBuildUploadComponent;
    expect(upload.workspaceId()).toBe('ws_1');
    expect(upload.workId()).toBeNull();
    upload.validated.emit({ workId: 'w-1', releaseId: 'r-2' } as WorkUpload);
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'works', 'w-1'], {
      queryParams: { release: 'r-2' },
    });
  });

  it('only takes finished files where nothing can be made in the browser', () => {
    const { element } = render(false);
    expect(element.textContent).not.toMatch(/From a template|From files|Create draft/);
    expect(element.querySelector('#work-file')).not.toBeNull();
  });
});
