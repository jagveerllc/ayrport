import { HttpClient } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { UPLOAD_HTTP } from '@jagveerllc/platform/http';
import { provideStubAuth, provideTestApi, StubAuthProvider } from '@jagveerllc/platform/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { packageGuideUrl } from './package-guide';
import { StudioBuildUploadComponent, type WorkUpload } from './studio-build-upload';

const base = '/api/workspaces/ws_1/works/g-1';
const resumeKey = 'ayrport.pendingUpload.ws_1.g-1';
const uploadId = '0f0e0d0c-0b0a-4909-8807-060504030201';

function upload(overrides: Partial<WorkUpload> = {}): WorkUpload {
  return {
    id: uploadId,
    workId: 'g-1',
    status: 'Processing',
    archiveBytes: 1024,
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

  function render(docs: string | null = 'https://example.com/docs/', canPublish = true) {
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
    fixture.componentRef.setInput('base', base);
    fixture.componentRef.setInput('resumeKey', resumeKey);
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
    const input = element.querySelector<HTMLInputElement>('#work-zip')!;
    Object.defineProperty(input, 'files', { value: [file] });
    input.dispatchEvent(new Event('change'));
  }

  const uploadButton = (element: HTMLElement) =>
    [...element.querySelectorAll('button')].find((b) => b.textContent?.includes('Upload version'))!;

  it('requires a multimedia manifest and links the packaging guide', () => {
    const { element } = render();
    expect(element.textContent).toContain('ayrport-game.json');
    expect(element.textContent).toContain('version 3 ZIP');
    const guide = [...element.querySelectorAll('a')].find((a) =>
      a.textContent?.includes('Packaging guide')
    );
    expect(guide?.getAttribute('href')).toBe('https://example.com/docs/publishing/');
  });

  it('uploads the ZIP, follows its processing and announces the validated release', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http, validated } = render();
    choose(element, new File([new Uint8Array(10)], 'game.zip', { type: 'application/zip' }));
    fixture.detectChanges();
    uploadButton(element).click();

    const post = http.expectOne({ method: 'POST', url: `${base}/uploads` });
    expect(post.request.headers.get('Content-Type')).toBe('application/zip');
    expect(post.request.headers.get('Ayrport-Release-Schema')).toBe('3');
    post.flush(upload({ status: 'Pending' }));
    await vi.advanceTimersByTimeAsync(0);
    expect(sessionStorage.getItem(resumeKey)).toBe(uploadId);

    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(`${base}/uploads/${uploadId}`).flush(upload());
    await vi.advanceTimersByTimeAsync(2000);
    http
      .expectOne(`${base}/uploads/${uploadId}`)
      .flush(upload({ status: 'Ready', releaseId: 'rel-2' }));
    await vi.advanceTimersByTimeAsync(0);

    expect(validated.map((value) => value.releaseId)).toEqual(['rel-2']);
    expect(sessionStorage.getItem(resumeKey)).toBeNull();
  });

  it('sends the version label with the upload, and clears it and the file once uploaded', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http } = render();
    choose(element, new File([new Uint8Array(10)], 'game.zip', { type: 'application/zip' }));
    const version = element.querySelector<HTMLInputElement>('#build-version')!;
    expect(version.maxLength).toBe(40);
    const emptied = vi.spyOn(element.querySelector<HTMLInputElement>('#work-zip')!, 'value', 'set');
    version.value = ' 1.2.0 beta ';
    version.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    uploadButton(element).click();

    http
      .expectOne({ method: 'POST', url: `${base}/uploads?version=1.2.0%20beta` })
      .flush(upload({ status: 'Pending' }));
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(element.querySelector<HTMLInputElement>('#build-version')!.value).toBe('');
    // The same file can be chosen again.
    expect(emptied).toHaveBeenCalledWith('');
    await vi.advanceTimersByTimeAsync(2000);
    http
      .expectOne(`${base}/uploads/${uploadId}`)
      .flush(upload({ status: 'Ready', releaseId: 'rel-2' }));
    await vi.advanceTimersByTimeAsync(0);
  });

  it('explains a refused build with what to change and its section of the guide', async () => {
    sessionStorage.setItem(resumeKey, uploadId);
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http, validated } = render();

    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(`${base}/uploads/${uploadId}`).flush(
      upload({
        status: 'Failed',
        errorCode: 'package-index-in-subfolder',
        detail: 'index.html is in a folder. ZIP its contents.',
      })
    );
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    const notice = element.querySelector('[data-testid="upload-problem"]')!;
    expect(notice.getAttribute('role')).toBe('alert');
    expect(notice.textContent).toContain('index.html is in a folder. ZIP its contents.');
    expect(notice.querySelector('a')?.getAttribute('href')).toBe(
      'https://example.com/docs/publishing/#package-index-in-subfolder'
    );
    expect(validated).toEqual([]);
    expect(sessionStorage.getItem(resumeKey)).toBeNull();
  });

  it('shows no guide link when the site has no docs', async () => {
    sessionStorage.setItem(resumeKey, uploadId);
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http } = render(null);

    await vi.advanceTimersByTimeAsync(2000);
    http
      .expectOne(`${base}/uploads/${uploadId}`)
      .flush(upload({ status: 'Failed', errorCode: 'invalid-package', detail: 'It didn’t pass.' }));
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    const notice = element.querySelector('[data-testid="upload-problem"]')!;
    expect(notice.textContent).toContain('It didn’t pass.');
    expect(notice.querySelector('a')).toBeNull();
    expect(element.textContent).not.toContain('Packaging guide');
  });

  it('keeps following an upload through a dropped connection, and forgets one that is gone', async () => {
    sessionStorage.setItem(resumeKey, uploadId);
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http } = render();
    const url = `${base}/uploads/${uploadId}`;

    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(url).error(new ProgressEvent('error'));
    await vi.advanceTimersByTimeAsync(2000);
    fixture.detectChanges();
    expect(element.querySelector('[role="alert"]')).toBeNull();
    expect(sessionStorage.getItem(resumeKey)).toBe(uploadId);

    http.expectOne(url).flush(null, { status: 404, statusText: 'Not Found' });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(element.querySelector('[role="alert"]')).not.toBeNull();
    expect(sessionStorage.getItem(resumeKey)).toBeNull();
  });

  it('explains an upload the API refuses before checking it', async () => {
    const { fixture, element, http } = render();
    choose(element, new File([new Uint8Array(10)], 'game.zip', { type: 'application/zip' }));
    fixture.detectChanges();
    uploadButton(element).click();
    http
      .expectOne({ method: 'POST', url: `${base}/uploads` })
      .flush(
        { code: 'empty-upload', detail: 'The ZIP is empty.' },
        { status: 400, statusText: 'Bad Request' }
      );
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('The ZIP is empty.');
  });

  it('refuses a file that is not a ZIP before uploading', () => {
    const { fixture, element } = render();
    choose(element, new File(['x'], 'game.rar'));
    fixture.detectChanges();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('nonempty ZIP');
    expect(uploadButton(element).disabled).toBe(true);
  });

  it('keeps the upload button off without publishing access', () => {
    const { fixture, element } = render('https://example.com/docs/', false);
    choose(element, new File([new Uint8Array(10)], 'game.zip'));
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
