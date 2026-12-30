import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { provideTestApp, StubAuthProvider } from '@jagveerllc/platform/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { stubObjectUrls, stubPictures } from '../games/media.testing';
import { CollectionEditorPage } from './collection-editor.page';
import { testCard, testCollection, testItems, testWork } from './collections.testing';

describe('CollectionEditorPage', () => {
  beforeEach(() => {
    stubObjectUrls();
    // Purple, with some yellow.
    stubPictures()([
      [61, 52, 139],
      [255, 183, 3],
    ]);
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  async function open(url: string, saved = [testWork('s', { title: 'Saved one' })]) {
    TestBed.configureTestingModule({
      providers: [
        provideTestApp({ auth: new StubAuthProvider().signIn() }),
        provideRouter([
          { path: 'collections/new', component: CollectionEditorPage },
          { path: 'collections/:id/edit', component: CollectionEditorPage },
          { path: '**', children: [] },
        ]),
        provideTestInstance({ kinds: ['game'] }),
      ],
    });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/bookmarks').flush(saved);
    const element = harness.routeNativeElement!;
    const settle = async () => {
      await new Promise((resolve) => setTimeout(resolve));
      await harness.fixture.whenStable();
      harness.detectChanges();
      http.match('/api/bookmarks/collections').forEach((r) => r.flush([]));
    };
    const press = async (name: string) => {
      [...element.querySelectorAll('button')].find((b) => b.textContent.trim() === name)!.click();
      await settle();
    };
    const choose = async (file: File) => {
      const input = element.querySelector<HTMLInputElement>('input[type="file"]')!;
      Object.defineProperty(input, 'files', { value: [file], configurable: true });
      // jsdom lets nobody empty a file field that a test filled.
      Object.defineProperty(input, 'value', { value: '', writable: true, configurable: true });
      input.dispatchEvent(new Event('change'));
      await settle();
    };
    const write = async (field: string, text: string) => {
      const input = element.querySelector<HTMLInputElement>(field)!;
      input.value = text;
      input.dispatchEvent(new Event('input'));
      await settle();
    };
    return { element, http, settle, press, choose, write };
  }
  const picture = (type = 'image/png') => new File(['x'], 'moon.png', { type });
  const names = (element: HTMLElement) =>
    [...element.querySelectorAll('.rows h3')].map((h) => h.textContent.trim());

  it('credits the original creator beside the title of a newly added artifact', async () => {
    const work = testWork('p', { title: 'A quiet sea', remixCredit: 'Harbor Press' });
    const { element, settle, press } = await open('/collections/new', [work]);
    await settle();
    await press(work.title);
    const entry = element.querySelector('.rows li')!;
    expect(entry.textContent).toContain('A quiet sea');
    expect(entry.textContent).toContain('Original creator · Harbor Press');
  });

  it('says that a collection is full instead of leaving out the title', async () => {
    const { element, http, settle, press } = await open('/collections/c-1/edit?add=new');
    http.expectOne('/api/collections/c-1').flush(testCollection({ items: testItems(100) }));
    await settle();
    http.expectOne('/api/works/resolve').flush([testWork('new')]);
    await settle();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('up to 100 titles');
    expect(names(element)).toHaveLength(100);
    await press('Remove');
    expect(names(element)).toHaveLength(99);
    expect(element.querySelector('[role="alert"]')).toBeNull();
  });

  it('is only for its owner', async () => {
    const { element, http, settle } = await open('/collections/c-1/edit');
    http.expectOne('/api/collections/c-1').flush(testCollection({ mine: false }));
    await settle();
    expect(element.querySelector('form')).toBeNull();
    expect(element.querySelector('[role="status"]')!.textContent).toContain('unavailable');
  });

  it('makes a collection with a cover, and the color that goes with it', async () => {
    const { element, http, settle, press, choose, write } = await open('/collections/new');
    await settle();
    expect(element.querySelector<HTMLButtonElement>('[type="submit"]')!.disabled).toBe(true);
    await write('[name="title"]', 'Moons');
    await press('Saved one');
    await choose(picture());
    await write('[aria-label="Note about Saved one"]', 'Quiet');
    const card = element.querySelector<HTMLElement>('.collection-preview .collection-card')!;
    expect(card.querySelector('h3')!.textContent.trim()).toBe('Moons');
    const [color] = [...element.querySelectorAll('.swatch[aria-pressed="true"]')].map((b) =>
      b.getAttribute('aria-label')
    );
    expect(color).toMatch(/^#[0-9a-f]{6}$/);
    expect(card.style.getPropertyValue('--title')).toBe(color);
    expect(card.querySelector('img')!.getAttribute('src')).toMatch(/^blob:/);
    await press('Save collection');
    const saved = http.expectOne((r) => r.method === 'PUT' && r.url !== '/api/bookmarks');
    const id = saved.request.url.split('/').at(-1)!;
    expect(saved.request.body).toEqual({
      title: 'Moons',
      introduction: '',
      visibility: 'private',
      coverId: null,
      color,
      items: [{ id: 's', note: 'Quiet' }],
      revision: 0,
    });
    saved.flush({ revision: 1 });
    await settle();
    const cover = http.expectOne(`/api/collections/${id}/cover`);
    expect((cover.request.body as FormData).get('file')).toBeInstanceOf(File);
    cover.flush({ status: 'Pending' }, { status: 202, statusText: 'Accepted' });
    await settle();
    expect(TestBed.inject(Router).url).toBe('/collections/' + id);
  });

  it('keeps the page when the cover was refused, and sends only that again', async () => {
    const { element, http, settle, press, choose } = await open('/collections/c-1/edit');
    http.expectOne('/api/collections/c-1').flush(testCollection());
    await settle();
    await choose(picture());
    await press('Save collection');
    http.expectOne('/api/collections/c-1').flush({ revision: 2 });
    await settle();
    http
      .expectOne('/api/collections/c-1/cover')
      .flush({ title: 'Too small.' }, { status: 422, statusText: 'Unprocessable' });
    await settle();
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('but not its cover');
    await press('Save collection');
    const again = http.expectOne('/api/collections/c-1');
    expect(again.request.body.revision).toBe(2);
    again.flush({ revision: 3 });
    await settle();
    http.expectOne('/api/collections/c-1/cover').flush({ status: 'Pending' });
    await settle();
    expect(TestBed.inject(Router).url).toBe('/collections/c-1');
  });

  it('takes the picture of a title instead of an uploaded one', async () => {
    const { element, http, settle, press } = await open('/collections/c-1/edit');
    const works = ['a', 'b'].map((id) => testWork(id, { coverUrl: `/p/${id}` }));
    const items = works.map((work) => ({ work, note: null }));
    const { cover } = testCard('1');
    http
      .expectOne('/api/collections/c-1')
      .flush(testCollection({ items, cover, color: '#123456' }));
    await settle();
    http.match(() => true);
    await press('Title b');
    http.match(() => true);
    // A color that the person picked stays.
    expect(element.querySelector<HTMLInputElement>('input[type="color"]')!.value).toBe('#123456');
    await press('Save collection');
    const saved = http.expectOne('/api/collections/c-1');
    expect(saved.request.body).toMatchObject({ coverId: 'b', color: '#123456' });
    saved.flush({ revision: 2 });
    await settle();
    const removed = http.expectOne('/api/collections/c-1/cover');
    expect(removed.request.method).toBe('DELETE');
    removed.flush(null);
    await settle();
    http.match(() => true);
  });

  it('keeps a cover that is still being checked, until the person takes it away', async () => {
    const { element, http, settle, press, write } = await open('/collections/c-1/edit');
    const checked = testCollection({ upload: { status: 'Processing' } });
    http.expectOne('/api/collections/c-1').flush(checked);
    await settle();
    expect(element.querySelector('app-cover-choice')!.textContent).toContain('being checked');
    await write('[name="title"]', 'Sea and poems');
    await press('Save collection');
    http.expectOne('/api/collections/c-1').flush({ revision: 2 });
    await settle();
    http.expectNone('/api/collections/c-1/cover');
    expect(TestBed.inject(Router).url).toBe('/collections/c-1');
  });

  it('takes away a cover that is still being checked', async () => {
    const { element, http, settle, press } = await open('/collections/c-1/edit');
    const checked = testCollection({ upload: { status: 'Pending' } });
    http.expectOne('/api/collections/c-1').flush(checked);
    await settle();
    await press('Remove picture');
    expect(element.querySelector('app-cover-choice')!.textContent).not.toContain('being checked');
    await press('Save collection');
    http.expectOne('/api/collections/c-1').flush({ revision: 2 });
    await settle();
    const removed = http.expectOne('/api/collections/c-1/cover');
    expect(removed.request.method).toBe('DELETE');
    removed.flush(null);
    await settle();
  });

  it('says that a title could not be added', async () => {
    const { element, http, settle } = await open('/collections/c-1/edit?add=new');
    http.expectOne('/api/collections/c-1').flush(testCollection());
    await settle();
    http.expectOne('/api/works/resolve').flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(element.querySelector('form [role="alert"]')!.textContent.trim()).not.toBe('');
  });

  it('refuses a picture that the server would refuse', async () => {
    const { element, settle, choose } = await open('/collections/new');
    await settle();
    await choose(picture('image/gif'));
    expect(element.querySelector('.field-error')!.textContent).toContain('PNG, JPEG or WebP');
    const large = picture();
    Object.defineProperty(large, 'size', { value: 17 * 1024 * 1024 });
    await choose(large);
    expect(element.querySelector('.field-error')!.textContent).toContain('16 MiB');
    expect(element.querySelector('.collection-preview img')).toBeNull();
  });
});
