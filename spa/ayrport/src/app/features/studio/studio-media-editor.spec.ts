import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ToastService } from '@jagveerllc/platform/ui';
import { stubObjectUrls, testImage } from '@/features/games/media.testing';
import { DEFAULT_MEDIA_LIMITS, type StudioMedia, processingErrorMessage } from './studio-media';
import { StudioMediaEditorComponent } from './studio-media-editor';

const base = '/api/workspaces/ws_1/games/g-1';

function item(id: string, overrides: Partial<StudioMedia> = {}): StudioMedia {
  const kind = overrides.kind ?? 'screenshot';
  return {
    id,
    kind,
    position: 0,
    altText: `Alt ${id}`,
    caption: kind === 'logo' ? null : `Caption ${id}`,
    createdAt: '2026-11-18T00:00:00Z',
    status: 'Ready',
    errorCode: null,
    image:
      overrides.status && overrides.status !== 'Ready'
        ? null
        : testImage(id, { kind, public: false }),
    ...overrides,
  };
}

const list = (items: StudioMedia[]) => ({ items, limits: DEFAULT_MEDIA_LIMITS });

describe('StudioMediaEditorComponent', () => {
  beforeEach(() => {
    stubObjectUrls();
    TestBed.configureTestingModule({
      imports: [StudioMediaEditorComponent],
      providers: [provideTestInstance(), provideHttpClient(), provideHttpClientTesting()],
    });
  });

  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  async function render(
    items: StudioMedia[],
    inputs: { canEdit?: boolean; isPublic?: boolean; canUpload?: boolean } = {}
  ) {
    const fixture = TestBed.createComponent(StudioMediaEditorComponent);
    fixture.componentRef.setInput('base', base);
    fixture.componentRef.setInput('canEdit', inputs.canEdit ?? true);
    fixture.componentRef.setInput('isPublic', inputs.isPublic ?? false);
    fixture.componentRef.setInput('canUpload', inputs.canUpload ?? true);
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(`${base}/media`).flush(list(items));
    await settle(fixture);
    // Ready images in the list are fetched with credentials.
    for (const entry of items.filter((i) => i.image))
      http
        .expectOne(`/api/games/g-1/media/${entry.id}/${entry.kind === 'logo' ? 'full' : 'thumb'}`)
        .flush(new Blob(['webp']));
    await settle(fixture);
    const element = fixture.nativeElement as HTMLElement;
    return { fixture, http, element, changed, toast: TestBed.inject(ToastService) };
  }

  async function settle(fixture: { whenStable(): Promise<unknown>; detectChanges(): void }) {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function chooseFile(element: HTMLElement, file: File) {
    const input = element.querySelector<HTMLInputElement>('#media-file')!;
    Object.defineProperty(input, 'files', { value: [file], configurable: true });
    input.dispatchEvent(new Event('change'));
  }

  function type(element: HTMLElement, selector: string, value: string) {
    const input = element.querySelector<HTMLInputElement | HTMLSelectElement>(selector)!;
    input.value = value;
    input.dispatchEvent(new Event(input instanceof HTMLSelectElement ? 'change' : 'input'));
  }

  const button = (element: HTMLElement, text: string) =>
    [...element.querySelectorAll<HTMLButtonElement>('button')].find(
      (b) => b.textContent!.trim() === text
    )!;

  it('lists the logo and gallery with their text and status', async () => {
    const { element } = await render([
      item('logo-1', { kind: 'logo' }),
      item('m-1'),
      item('m-2', { status: 'Processing', position: 1 }),
      item('m-3', { status: 'Failed', errorCode: 'image-dimensions', position: 2 }),
    ]);
    const rows = [...element.querySelectorAll('li[data-media-id]')];
    expect(rows.map((row) => row.getAttribute('data-media-id'))).toEqual([
      'logo-1',
      'm-1',
      'm-2',
      'm-3',
    ]);
    expect(rows[0].textContent).toContain('Logo');
    expect(rows[1].textContent!.replace(/\s+/g, ' ')).toContain('Gameplay screenshot · 1 of 3');
    expect(rows[1].textContent).toContain('Caption m-1');
    expect(rows[1].querySelector('img')!.getAttribute('src')).toMatch(/^blob:/);
    expect(rows[2].querySelector('[data-testid="media-status"]')!.textContent).toBe('Processing…');
    expect(rows[3].textContent).toContain('gallery images at least 320 × 180');
    expect(element.querySelector('[data-testid="public-warning"]')).toBeNull();
  });

  it('explains when images appear on a published game', async () => {
    const { element } = await render([], { isPublic: true });
    expect(element.querySelector('[data-testid="public-warning"]')!.textContent).toContain(
      'Changes to a published game’s gallery are public'
    );
  });

  it('refuses files of another kind, or too large, before uploading', async () => {
    const { fixture, element } = await render([]);
    chooseFile(element, new File(['GIF'], 'shot.gif', { type: 'image/gif' }));
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('WebP or SVG');

    const drawing = new File(['<svg/>'], 'scene.svg', { type: 'image/svg+xml' });
    Object.defineProperty(drawing, 'size', { value: DEFAULT_MEDIA_LIMITS.maxSvgBytes + 1 });
    chooseFile(element, drawing);
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('at most 512 KiB');

    const huge = new File(['x'], 'huge.png', { type: 'image/png' });
    Object.defineProperty(huge, 'size', { value: DEFAULT_MEDIA_LIMITS.maxBytes + 1 });
    chooseFile(element, huge);
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('at most 16 MiB');
    expect(element.querySelector<HTMLButtonElement>('[data-testid="media-upload"]')!.disabled).toBe(
      true
    );
  });

  it('takes a drawing for the gallery and not for the logo', async () => {
    const { fixture, element } = await render([]);
    chooseFile(element, new File(['<svg/>'], 'scene.svg', { type: 'image/svg+xml' }));
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')).toBeNull();
    expect(element.querySelector('img[alt="The chosen image"]')).not.toBeNull();

    const kind = element.querySelector<HTMLSelectElement>('#media-kind')!;
    kind.value = 'logo';
    kind.dispatchEvent(new Event('change'));
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('for the logo');
    expect(element.querySelector('img[alt="The chosen image"]')).toBeNull();
    expect(element.querySelector<HTMLInputElement>('#media-file')!.accept).not.toContain('svg');
  });

  it('uploads with alt text, polls until the image is ready, and reports the change', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http, changed, toast } = await render([]);
    const success = vi.spyOn(toast, 'success');
    const submit = element.querySelector<HTMLButtonElement>('[data-testid="media-upload"]')!;

    chooseFile(element, new File(['png'], 'shot.png', { type: 'image/png' }));
    await settle(fixture);
    expect(submit.disabled).toBe(true);
    type(element, '#media-alt', '  A ship over a moon ');
    type(element, '#media-caption', 'Lift off');
    await settle(fixture);
    expect(element.querySelector('img[alt="The chosen image"]')!.getAttribute('src')).toMatch(
      /^blob:/
    );
    submit.click();
    await settle(fixture);

    const upload = http.expectOne(`${base}/media`);
    expect(upload.request.method).toBe('POST');
    const form = upload.request.body as FormData;
    expect(form.get('kind')).toBe('screenshot');
    expect(form.get('altText')).toBe('A ship over a moon');
    expect(form.get('caption')).toBe('Lift off');
    expect((form.get('file') as File).name).toBe('shot.png');
    upload.flush(item('m-9', { status: 'Pending' }), { status: 202, statusText: 'Accepted' });
    await settle(fixture);
    expect(element.querySelector('[data-testid="media-status"]')!.textContent).toBe('Processing…');

    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(`${base}/media/m-9`).flush(item('m-9', { status: 'Processing' }));
    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(`${base}/media/m-9`).flush(item('m-9'));
    await settle(fixture);
    http.expectOne(`${base}/media`).flush(list([item('m-9')]));
    await settle(fixture);
    http.expectOne('/api/games/g-1/media/m-9/thumb').flush(new Blob(['webp']));
    await settle(fixture);

    expect(success).toHaveBeenCalledWith('The image is ready.');
    expect(changed).toHaveBeenCalledTimes(1);
    expect(element.querySelector('[data-testid="media-status"]')!.textContent).toBe('Ready');
  });

  it('shows why the processor refused an upload', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, element, http, changed, toast } = await render([
      item('m-1', { status: 'Pending' }),
    ]);
    const error = vi.spyOn(toast, 'error');
    await vi.advanceTimersByTimeAsync(2000);
    http
      .expectOne(`${base}/media/m-1`)
      .flush(item('m-1', { status: 'Failed', errorCode: 'invalid-image' }));
    await settle(fixture);
    expect(error).toHaveBeenCalledWith(expect.stringContaining('single, complete still image'));
    expect(element.querySelector('li')!.textContent).toContain('Not accepted');
    expect(changed).not.toHaveBeenCalled();
  });

  it('shows the API’s reason when an upload is refused', async () => {
    const { fixture, element, http } = await render([]);
    chooseFile(element, new File(['gif'], 'shot.png', { type: 'image/png' }));
    type(element, '#media-alt', 'Alt');
    await settle(fixture);
    element.querySelector<HTMLButtonElement>('[data-testid="media-upload"]')!.click();
    await settle(fixture);
    http
      .expectOne(`${base}/media`)
      .flush(
        { code: 'unsupported-image', detail: 'Upload a PNG, JPEG or WebP image.' },
        { status: 415, statusText: 'Unsupported Media Type' }
      );
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')!.textContent).toContain(
      'Upload a PNG, JPEG or WebP image.'
    );
  });

  it('a logo has no caption, and a full gallery can still take a logo', async () => {
    const gallery = Array.from({ length: 8 }, (_, i) => item(`m-${i}`, { position: i }));
    const { fixture, element } = await render(gallery);
    expect(element.textContent).toContain('The gallery is full (8 images)');
    type(element, '#media-kind', 'logo');
    await settle(fixture);
    expect(element.querySelector('#media-caption')).toBeNull();
    expect(element.textContent).not.toContain('The gallery is full');
  });

  it('edits alt text and caption, and reports a change to a ready image', async () => {
    const { fixture, element, http, changed } = await render([item('m-1')]);
    button(element, 'Edit text').click();
    await settle(fixture);
    type(element, '#alt-m-1', 'A clearer description');
    type(element, '#caption-m-1', '');
    type(element, '#kind-m-1', 'illustration');
    await settle(fixture);
    button(element, 'Save').click();
    await settle(fixture);

    const patch = http.expectOne(`${base}/media/m-1`);
    expect(patch.request.method).toBe('PATCH');
    expect(patch.request.body).toEqual({
      altText: 'A clearer description',
      caption: null,
      kind: 'illustration',
    });
    patch.flush(
      item('m-1', { altText: 'A clearer description', caption: null, kind: 'illustration' })
    );
    await settle(fixture);
    // The row and its image stay: only the text changed.
    expect(element.querySelector('li')!.textContent).toContain('A clearer description');
    expect(changed).toHaveBeenCalledTimes(1);
  });

  it('moves a gallery image by sending the whole new order', async () => {
    const { fixture, element, http, changed } = await render([
      item('logo-1', { kind: 'logo' }),
      item('m-1'),
      item('m-2', { position: 1 }),
    ]);
    expect(
      element.querySelector<HTMLButtonElement>('[aria-label="Move earlier: Alt m-1"]')!.disabled
    ).toBe(true);
    element.querySelector<HTMLButtonElement>('[aria-label="Move later: Alt m-1"]')!.click();
    await settle(fixture);

    const order = http.expectOne(`${base}/media/order`);
    expect(order.request.method).toBe('PUT');
    expect(order.request.body).toEqual({ mediaIds: ['m-2', 'm-1'] });
    order.flush(
      list([item('logo-1', { kind: 'logo' }), item('m-2'), item('m-1', { position: 1 })])
    );
    await settle(fixture);
    expect(
      [...element.querySelectorAll('li[data-media-id]')].map((row) =>
        row.getAttribute('data-media-id')
      )
    ).toEqual(['logo-1', 'm-2', 'm-1']);
    expect(changed).toHaveBeenCalledTimes(1);
  });

  it('removes an image only after confirmation', async () => {
    const { fixture, element, http, changed, toast } = await render([item('m-1')], {
      isPublic: true,
    });
    const success = vi.spyOn(toast, 'success');
    button(element, 'Remove').click();
    await settle(fixture);
    const dialog = element.querySelector('app-confirm-dialog')!;
    expect(dialog.textContent).toContain('This also removes it from the public listing.');
    dialog.querySelector<HTMLButtonElement>('[data-testid="confirm"]')!.click();
    await settle(fixture);

    const remove = http.expectOne(`${base}/media/m-1`);
    expect(remove.request.method).toBe('DELETE');
    remove.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(element.querySelector('li[data-media-id]')).toBeNull();
    expect(element.querySelector('app-confirm-dialog')).toBeNull();
    expect(success).toHaveBeenCalledWith('Image removed.');
    expect(changed).toHaveBeenCalledTimes(1);
  });

  it('without publishing rights or upload support, offers only removal', async () => {
    const { element } = await render([item('m-1')], { canEdit: false, canUpload: false });
    expect(button(element, 'Edit text').disabled).toBe(true);
    expect(button(element, 'Remove').disabled).toBe(false);
    expect(element.querySelector('#media-file')).toBeNull();
    expect(element.textContent).toContain('Image uploads are unavailable on this Ayrport.');
  });

  it('explains why the processor refused an image', () => {
    expect(processingErrorMessage('image-too-large')).toContain('16 MiB');
    expect(processingErrorMessage('unsupported-image')).toContain('PNG, JPEG or WebP');
    expect(processingErrorMessage('invalid-image')).toContain('complete still image');
    expect(processingErrorMessage('image-dimensions')).toContain('128 × 128');
    expect(processingErrorMessage('retained-quota-exceeded')).toContain('storage allowance');
    expect(processingErrorMessage('processing-failed')).toContain('Try another export');
    expect(processingErrorMessage(null)).toContain('Try another export');
  });
});
