import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Router, provideRouter } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { MyProfile, type ProfileSummary } from '@jagveerllc/platform/profiles';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance, withoutAuthoring } from '@/core/instance.testing';
import type { Workspace } from '@/api/types';
import { testWorkspace } from '@/core/workspaces/workspace.testing';
import { StudioDraftComponent } from './studio-draft';
import { type ArtifactProject, isProject } from '../artifact/project';
import { blankProject } from '../artifact/starter';
import { StudioBuildUploadComponent, type WorkUpload } from './studio-build-upload';
import { StudioStart } from './studio-start';

function render(
  authoring = true,
  workspace: Partial<Omit<Workspace, 'entitlements'>> = {},
  me: Partial<ProfileSummary> | null = { handle: 'ada', name: 'Ada L.' }
) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideStubAuth(new StubAuthProvider().signIn()),
      {
        provide: MyProfile,
        useValue: { profile: signal<ProfileSummary | null>(me as ProfileSummary | null) },
      },
      provideTestInstance({
        artifactStudioEnabled: authoring,
        customization: authoring ? {} : withoutAuthoring,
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

describe('Studio creation', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('creates one editable, independent project and retries the same title after an error', async () => {
    const { click, fill, request, settle, navigate } = render();
    await fill('#work-title', 'Night walk');
    await click('Create draft');
    const first = request();
    const key = first.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    expect(first.request.body).toEqual({
      title: 'Night walk',
      initialDraft: blankProject('Night walk', 'Arcade'),
    });
    expect(isProject(first.request.body.initialDraft)).toBe(true);
    first.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    await click('Create draft');
    const again = request();
    expect(again.request.headers.get('Idempotency-Key')).toBe(key);
    again.flush({ id: 'new' });
    await settle();
    expect(navigate).toHaveBeenCalledWith(['/w', 'arcade', 'works', 'new', 'edit']);
  });

  it('keeps even the first line of an idea off the wire and out of the title', async () => {
    const { click, fill, title, navigate, request, settle } = render();
    await click('My idea');
    await fill('#local-idea', 'A night flight. Private notes');
    expect(title.value).toBe('');
    await fill('#work-title', 'Clouds');
    await click('Create draft');
    const post = request();
    expect(post.request.body).toEqual({
      title: 'Clouds',
      initialDraft: blankProject('Clouds', 'Arcade'),
    });
    post.flush({ id: 'p' });
    await settle();
    const [path, extras] = navigate.mock.calls[0];
    expect(path).toEqual(['/w', 'arcade', 'works', 'p', 'edit']);
    expect(extras?.state).toBeUndefined();
    const info = extras!.info as StudioStart;
    expect(info.takeBrief('other', 'p')).toBe('');
    const author = TestBed.inject(AuthService).userId();
    expect(info.takeBrief(author, 'p')).toBe('A night flight. Private notes');
    expect(info.takeBrief(author, 'p')).toBe('');
  });

  it('names its maker in the file: the Team, or whom everybody sees in a Personal workspace', async () => {
    const maker = async (...given: Parameters<typeof render>) => {
      TestBed.resetTestingModule();
      const { click, fill, request, settle } = render(...given);
      await fill('#work-title', 'A <script> & more');
      await click('Create draft');
      const post = request();
      const { files } = post.request.body.initialDraft as ArtifactProject;
      const text = (path: string) =>
        (files.find((file) => file.path === path) as { text: string }).text;
      expect(text('index.html')).toContain('<title>A &lt;script> &amp; more</title>');
      const contents = JSON.parse(text('ayr.json'));
      expect(contents).toMatchObject({ format: '0.9', title: 'A <script> & more', language: 'en' });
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

  it('opens the title that a file became, or already belonged to', async () => {
    const { click, element, fixture, navigate, settle } = render();
    await click('Upload a file');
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

  it('only takes files where nothing can be made in the browser', () => {
    const { element } = render(false);
    expect(element.textContent).not.toMatch(/Start blank|My idea|Create draft/);
    expect(element.querySelector('#work-file')).not.toBeNull();
  });
});
