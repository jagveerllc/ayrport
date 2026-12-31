import { HttpClient } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { UPLOAD_HTTP } from '@jagveerllc/platform/http';
import { provideStubAuth, provideTestApi, StubAuthProvider } from '@jagveerllc/platform/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { packageGuideUrl } from './package-guide';
import { StudioBuildUploadComponent } from './studio-build-upload';
import type { WorkUpload } from './uploads';

const url = '/api/workspaces/ws_1/uploads';
const resumeKey = 'ayrport.pendingUpload.ws_1.g-1';
const uploadId = '0f0e0d0c-0b0a-4909-8807-060504030201';

function upload(overrides: Partial<WorkUpload> = {}): WorkUpload {
  return {
    id: uploadId,
    workId: 'g-1',
    status: 'Processing',
    bytes: 1024,
    releaseId: null,
    errorCode: null,
    detail: null,
    ...overrides,
  };
}

describe('StudioBuildUploadComponent', () => {
  afterEach(() => {
    vi.useRealTimers();
    sessionStorage.clear();
    TestBed.inject(HttpTestingController).verify();
  });

  function render({
    docs = 'https://example.com/docs/' as string | null,
    canPublish = true,
    workId = 'g-1' as string | null,
  } = {}) {
    TestBed.configureTestingModule({
      imports: [StudioBuildUploadComponent],
      providers: [
        provideTestInstance({
          customization: {
            links: docs ? [{ key: 'documentation', label: 'Docs', url: docs }] : [],
          },
        }),
        provideStubAuth(new StubAuthProvider()),
        provideTestApi(),
        { provide: UPLOAD_HTTP, useExisting: HttpClient },
      ],
    });
    const fixture = TestBed.createComponent(StudioBuildUploadComponent);
    fixture.componentRef.setInput('workspaceId', 'ws_1');
    fixture.componentRef.setInput('workId', workId);
    fixture.componentRef.setInput('canPublish', canPublish);
    const validated: WorkUpload[] = [];
    fixture.componentInstance.validated.subscribe((value) => validated.push(value));
    fixture.detectChanges();
    return {
      fixture,
      element: fixture.nativeElement as HTMLElement,
      http: TestBed.inject(HttpTestingController),
      validated,
    };
  }

  function choose(element: HTMLElement, file: File): void {
    const input = element.querySelector<HTMLInputElement>('#work-file')!;
    Object.defineProperty(input, 'files', { value: [file] });
    input.dispatchEvent(new Event('change'));
  }

  const uploadButton = (element: HTMLElement) =>
    [...element.querySelectorAll('button')].find((b) => /^\s*Upload\s*$/.test(b.textContent))!;

  const file = (name = 'game.ayr') => new File([new Uint8Array(10)], name);

  it('says that everything comes from the file, and links the guide', () => {
    const { element } = render();
    expect(element.textContent).toContain('come from the file');
    const guide = [...element.querySelectorAll('a')].find((a) =>
      a.textContent.includes('How to make an .ayr file')
    );
    expect(guide?.getAttribute('href')).toBe('https://example.com/docs/publishing/');
  });

  it('uploads a version of the title, follows its check and says which version it is', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http, validated } = render();
    choose(element, file());
    fixture.detectChanges();
    expect(fixture.componentInstance.hasEdits()).toBe(true);
    const emptied = vi.spyOn(
      element.querySelector<HTMLInputElement>('#work-file')!,
      'value',
      'set'
    );
    uploadButton(element).click();

    const post = http.expectOne({ method: 'POST', url: `${url}?work=g-1` });
    expect(post.request.headers.get('Content-Type')).toBe('application/vnd.ayrport.ayr+zip');
    post.flush(upload({ status: 'Pending' }));
    await vi.advanceTimersByTimeAsync(0);
    expect(sessionStorage.getItem(resumeKey)).toBe(uploadId);
    // The same file can be chosen again.
    expect(emptied).toHaveBeenCalledWith('');
    expect(fixture.componentInstance.hasEdits()).toBe(false);

    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(`${url}/${uploadId}`).flush(upload());
    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(`${url}/${uploadId}`).flush(upload({ status: 'Ready', releaseId: 'rel-2' }));
    await vi.advanceTimersByTimeAsync(0);

    expect(validated.map((value) => value.releaseId)).toEqual(['rel-2']);
    expect(sessionStorage.getItem(resumeKey)).toBeNull();
  });

  it('uploads a new title without naming one, and remembers it apart from the others', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http, validated } = render({ workId: null });
    choose(element, file());
    fixture.detectChanges();
    uploadButton(element).click();
    http.expectOne({ method: 'POST', url }).flush(upload({ status: 'Pending', workId: null }));
    await vi.advanceTimersByTimeAsync(0);
    expect(sessionStorage.getItem('ayrport.pendingUpload.ws_1.new')).toBe(uploadId);
    await vi.advanceTimersByTimeAsync(2000);
    http
      .expectOne(`${url}/${uploadId}`)
      .flush(upload({ status: 'Ready', workId: 'g-9', releaseId: 'rel-1' }));
    await vi.advanceTimersByTimeAsync(0);
    expect(validated.map((value) => value.workId)).toEqual(['g-9']);
  });

  it('explains a refused build with what to change and its section of the guide', async () => {
    sessionStorage.setItem(resumeKey, uploadId);
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http, validated } = render();

    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(`${url}/${uploadId}`).flush(
      upload({
        status: 'Failed',
        errorCode: 'package-duplicate-path',
        detail: 'Two names in the file are the same: media/A.png (FILE-4).',
      })
    );
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    const notice = element.querySelector('[data-testid="upload-problem"]')!;
    expect(notice.getAttribute('role')).toBe('alert');
    expect(notice.textContent).toContain(
      'Two names in the file are the same: media/A.png (FILE-4).'
    );
    expect(notice.querySelector('a')?.getAttribute('href')).toBe(
      'https://example.com/docs/publishing/#package-duplicate-path'
    );
    expect(validated).toEqual([]);
    expect(sessionStorage.getItem(resumeKey)).toBeNull();
  });

  it('shows no guide link when the site has no docs', async () => {
    sessionStorage.setItem(resumeKey, uploadId);
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http } = render({ docs: null });

    await vi.advanceTimersByTimeAsync(2000);
    http
      .expectOne(`${url}/${uploadId}`)
      .flush(upload({ status: 'Failed', errorCode: 'invalid-package', detail: 'It didn’t pass.' }));
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    const notice = element.querySelector('[data-testid="upload-problem"]')!;
    expect(notice.textContent).toContain('It didn’t pass.');
    expect(notice.querySelector('a')).toBeNull();
    expect(element.textContent).not.toContain('How to make');
  });

  it('keeps following an upload through a dropped connection, and forgets one that is gone', async () => {
    sessionStorage.setItem(resumeKey, uploadId);
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http } = render();
    const status = `${url}/${uploadId}`;

    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(status).error(new ProgressEvent('error'));
    await vi.advanceTimersByTimeAsync(2000);
    fixture.detectChanges();
    expect(element.querySelector('[role="alert"]')).toBeNull();
    expect(sessionStorage.getItem(resumeKey)).toBe(uploadId);

    http.expectOne(status).flush(null, { status: 404, statusText: 'Not Found' });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(element.querySelector('[role="alert"]')).not.toBeNull();
    expect(sessionStorage.getItem(resumeKey)).toBeNull();
  });

  it('explains an upload the API refuses before checking it', async () => {
    const { fixture, element, http } = render();
    choose(element, file());
    fixture.detectChanges();
    uploadButton(element).click();
    http
      .expectOne({ method: 'POST', url: `${url}?work=g-1` })
      .flush(
        { code: 'empty-upload', detail: 'The file is empty.' },
        { status: 400, statusText: 'Bad Request' }
      );
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('The file is empty.');
  });

  it('refuses another kind of file before uploading', () => {
    const { fixture, element } = render();
    choose(element, file('game.zip'));
    fixture.detectChanges();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('Choose an .ayr file');
    expect(uploadButton(element).disabled).toBe(true);
  });

  it('keeps the upload button off without publishing access', () => {
    const { fixture, element } = render({ canPublish: false });
    choose(element, file());
    fixture.detectChanges();
    expect(uploadButton(element).disabled).toBe(true);
  });
});

describe('packageGuideUrl', () => {
  it('builds guide links under the docs root, with or without its trailing slash', () => {
    expect(packageGuideUrl('https://example.com/docs', 'package-link')).toBe(
      'https://example.com/docs/publishing/#package-link'
    );
    expect(packageGuideUrl('https://example.com/docs/', '<b>')).toBe(
      'https://example.com/docs/publishing/'
    );
    expect(packageGuideUrl(null, 'package-link')).toBeNull();
  });
});
