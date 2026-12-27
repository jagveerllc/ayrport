import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { GameGalleryComponent } from './game-gallery';
import { type MediaImage, still } from './game-media';
import { stubObjectUrls, testImage } from './media.testing';

describe('GameGalleryComponent', () => {
  beforeEach(() => {
    stubObjectUrls();
    TestBed.configureTestingModule({
      imports: [GameGalleryComponent],
      providers: [provideTestInstance(), provideHttpClient(), provideHttpClientTesting()],
    });
  });

  afterEach(() => TestBed.inject(HttpTestingController).verify());

  function render(images: MediaImage[]) {
    const fixture = TestBed.createComponent(GameGalleryComponent);
    fixture.componentRef.setInput('title', 'Space Rocks');
    fixture.componentRef.setInput('images', images);
    fixture.detectChanges();
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  it('renders nothing without images', () => {
    expect(render([]).element.querySelector('section')).toBeNull();
  });

  /** Opens a picture in the dialog, which jsdom can't show. */
  function enlarge(images: MediaImage[], index = 0) {
    const { fixture, element } = render(images);
    const dialog = element.querySelector('dialog')!;
    dialog.showModal = () => dialog.setAttribute('open', '');
    element.querySelectorAll<HTMLButtonElement>('.shot')[index].click();
    fixture.detectChanges();
    const press = (name: string) => {
      dialog.querySelector<HTMLButtonElement>(`[aria-label="${name}"]`)!.click();
      fixture.detectChanges();
    };
    const shown = () => dialog.querySelector('.gallery-dialog-image')?.getAttribute('src');
    return { fixture, dialog, press, shown };
  }

  it('lets a moving drawing move only when it is opened, and not for people who asked for less motion', () => {
    const drawing = testImage('m-1');
    drawing.renditions.full.animated = true;
    const moving = '/api/games/g-1/media/m-1/full';
    expect(still(drawing).url).toBe('/api/games/g-1/media/m-1/preview');
    expect(still(testImage('m-1')).url).toBe(moving);
    expect(enlarge([drawing]).shown()).toBe(moving);

    vi.stubGlobal('matchMedia', (query: string) => ({
      matches: query.includes('prefers-reduced-motion'),
      addEventListener: () => {},
      removeEventListener: () => {},
    }));
    expect(enlarge([drawing]).shown()).toBe('/api/games/g-1/media/m-1/preview');
    vi.unstubAllGlobals();
  });

  it('shows public images in their order, each with its shape', () => {
    const { element } = render([
      testImage('m-1', { caption: 'Lift off' }),
      testImage('m-2', { kind: 'illustration', caption: null, altText: 'A comet' }),
    ]);
    const shots = [...element.querySelectorAll<HTMLButtonElement>('.shot')];
    expect(shots.map((shot) => shot.getAttribute('aria-label'))).toEqual([
      'Enlarge image: Lift off',
      'Enlarge image: A comet',
    ]);
    const image = shots[0].querySelector('img')!;
    expect(image.getAttribute('src')).toBe('/api/games/g-1/media/m-1/preview');
    expect(image.alt).toBe('Alt text for m-1');
    expect([image.width, image.height]).toEqual([960, 540]);
    // Only the preview of a picture is read until it is opened.
    expect(element.querySelector('.gallery-dialog-image')).toBeNull();
  });

  it('opens the picture that was chosen, with what it is and its caption', () => {
    const { dialog, shown } = enlarge([testImage('m-1'), testImage('m-2')], 1);
    expect(shown()).toBe('/api/games/g-1/media/m-2/full');
    expect(dialog.querySelector('.gallery-kind')!.textContent).toBe('Gameplay screenshot');
    expect(dialog.textContent).toContain('Caption for m-2');
    expect(dialog.textContent).toContain('2 / 2');
  });

  it('retries a picture that failed, and clears the failure on the next one', () => {
    const { fixture, dialog, press, shown } = enlarge([testImage('m-1'), testImage('m-2')]);
    const fail = () => {
      dialog.querySelector('.gallery-dialog-image')!.dispatchEvent(new Event('error'));
      fixture.detectChanges();
      expect(dialog.querySelector('[role="status"]')!.textContent).toContain("couldn't load");
    };
    fail();
    dialog.querySelector<HTMLButtonElement>('.gallery-error button')!.click();
    fixture.detectChanges();
    expect(shown()).toContain('m-1');
    fail();
    press('Next image');
    expect(shown()).toContain('m-2');
  });

  it('zooms the full image and returns to fit when moving between images', () => {
    const { fixture, dialog, press, shown } = enlarge([testImage('m-1'), testImage('m-2')]);
    const zoom = dialog.querySelector<HTMLButtonElement>('[aria-pressed]')!;
    zoom.click();
    fixture.detectChanges();
    expect(dialog.querySelector('.gallery-zoomed')).not.toBeNull();
    expect(zoom.textContent).toContain('Fit');
    press('Next image');
    expect(zoom.getAttribute('aria-pressed')).toBe('false');
    expect(shown()).toContain('m-2');
  });

  it('steps through images, wrapping at either end', () => {
    const { press, shown } = enlarge([testImage('m-1'), testImage('m-2'), testImage('m-3')]);
    press('Previous image');
    expect(shown()).toContain('m-3');
    press('Next image');
    press('Next image');
    expect(shown()).toContain('m-2');
  });

  it('fetches private images with credentials', () => {
    const { element } = render([testImage('m-1', { public: false })]);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/games/g-1/media/m-1/preview').flush(new Blob(['webp']));
    expect(element.querySelector('.shot img')!.getAttribute('src')).toMatch(/^blob:media-/);
  });
});
