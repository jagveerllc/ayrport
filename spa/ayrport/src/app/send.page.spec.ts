import { HttpClient, HttpEventType } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { UPLOAD_HTTP } from '@jagveerllc/platform/http';
import { provideStubAuth, provideTestApi, StubAuthProvider } from '@jagveerllc/platform/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { SendPage } from './send.page';

const work = {
  kind: 'game',
  title: 'Harbour',
  state: 'Waiting',
  files: [
    { kind: 'build', description: null, received: false },
    { kind: 'picture', description: 'Boats at night', received: false },
  ],
};

describe('SendPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  const link = new BehaviorSubject<string | null>(null);

  function render() {
    link.next('ayrport_send_key');
    TestBed.configureTestingModule({
      imports: [SendPage],
      providers: [
        { provide: ActivatedRoute, useValue: { fragment: link } },
        provideTestInstance(),
        provideStubAuth(new StubAuthProvider()),
        provideTestApi(),
        { provide: UPLOAD_HTTP, useExisting: HttpClient },
      ],
    });
    const fixture = TestBed.createComponent(SendPage);
    const http = TestBed.inject(HttpTestingController);
    return { fixture, http, page: fixture.nativeElement as HTMLElement };
  }

  function open(answer: object = work) {
    const rendered = render();
    const request = rendered.http.expectOne('/api/upload-links');
    expect(request.request.headers.get('X-Upload-Link')).toBe('ayrport_send_key');
    request.flush(answer);
    rendered.fixture.detectChanges();
    return rendered;
  }

  function choose(page: HTMLElement, index: number): void {
    const input = page.querySelector<HTMLInputElement>(`#file-${index}`)!;
    Object.defineProperty(input, 'files', { value: [new File(['x'], 'x')] });
    input.dispatchEvent(new Event('change'));
  }

  it('removes the upload secret from history while preserving the rest of the URL', () => {
    const original = window.location.href;
    try {
      window.history.replaceState({ from: 'chat' }, '', '/send?lang=en#ayrport_send_key');
      open();
      expect(window.location.hash).toBe('');
      expect(window.location.pathname + window.location.search).toBe('/send?lang=en');
      expect(window.history.state).toEqual({ from: 'chat' });
    } finally {
      window.history.replaceState(null, '', original);
    }
  });

  it('takes each file with the link and says when all are there', () => {
    const { fixture, http, page } = open();
    expect(page.textContent).toContain('Harbour');
    expect(page.querySelector<HTMLInputElement>('#file-1')?.accept).not.toContain('svg');
    expect([...page.querySelectorAll('label')].map((label) => label.textContent?.trim())).toEqual([
      'Build',
      'Boats at night',
    ]);

    // Both at once: the second answer doesn't know of the first.
    choose(page, 0);
    choose(page, 1);
    const build = http.expectOne('/api/upload-links/files/0');
    const cover = http.expectOne('/api/upload-links/files/1');
    expect(build.request.headers.get('X-Upload-Link')).toBe('ayrport_send_key');
    expect(build.request.headers.get('Ayrport-Release-Schema')).toBe('3');
    expect(cover.request.headers.has('Ayrport-Release-Schema')).toBe(false);
    build.event({ type: HttpEventType.UploadProgress, loaded: 1, total: 4 });
    fixture.detectChanges();
    expect(page.querySelector('progress')!.value).toBe(25);
    build.flush(work);
    fixture.detectChanges();
    expect(page.querySelector('[data-testid="send-done"]')).toBeNull();
    cover.flush(work);
    fixture.detectChanges();

    expect(page.querySelectorAll('input')).toHaveLength(0);
    expect(page.querySelector('[data-testid="send-done"]')).not.toBeNull();
  });

  it('takes the pictures of a listing, and says who sees them', () => {
    const picture = { kind: 'picture', received: false };
    const { fixture, http, page } = open({
      ...work,
      kind: 'game',
      artwork: true,
      files: [
        { ...picture, role: 'logo', description: 'A wave' },
        { ...picture, role: 'screenshot', description: 'The first level' },
      ],
    });
    expect(page.textContent).toContain('Everyone who can open this title');
    expect(page.textContent).not.toContain('draft');
    const accepted = [...page.querySelectorAll('input')].map((input) => input.accept);
    expect(accepted[0]).not.toContain('svg');
    expect(accepted[1]).toContain('svg');
    expect(
      [...page.querySelectorAll('li')].map((item) => item.querySelector('p')?.textContent)
    ).toEqual(['Logo', 'Screenshot']);

    for (const index of [0, 1]) {
      choose(page, index);
      http.expectOne(`/api/upload-links/files/${index}`).flush({});
    }
    fixture.detectChanges();
    expect(page.querySelector('[data-testid="send-done"]')!.textContent).toContain('checked');
  });

  it('says why a file was refused and takes another', () => {
    const { fixture, http, page } = open();
    choose(page, 1);
    http
      .expectOne('/api/upload-links/files/1')
      .flush({ detail: 'Use a PNG.' }, { status: 415, statusText: 'Unsupported Media Type' });
    fixture.detectChanges();

    expect(page.querySelector('[role="alert"]')!.textContent).toBe('Use a PNG.');
    expect(page.querySelector<HTMLInputElement>('#file-1')!.disabled).toBe(false);
  });

  it('starts again for another link in the same tab', () => {
    const { fixture, http, page } = open();
    choose(page, 0);
    const sending = http.expectOne('/api/upload-links/files/0');
    link.next('ayrport_send_other');

    expect(sending.cancelled).toBe(true);
    const request = http.expectOne('/api/upload-links');
    expect(request.request.headers.get('X-Upload-Link')).toBe('ayrport_send_other');
    request.flush({ ...work, title: 'Another harbour' });
    fixture.detectChanges();
    expect(page.textContent).toContain('Another harbour');
    expect(page.querySelector('progress')).toBeNull();
  });

  it('says when the link has ended', () => {
    const { fixture, http, page } = render();
    http
      .expectOne('/api/upload-links')
      .flush({ code: 'upload-link-ended' }, { status: 404, statusText: 'Not Found' });
    fixture.detectChanges();

    expect(page.querySelector('[data-testid="send-ended"]')).not.toBeNull();
  });
});
