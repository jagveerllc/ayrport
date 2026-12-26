import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { stubObjectUrls, testImage } from '../games/media.testing';
import { StudioColorComponent } from './studio-color';

describe('StudioColorComponent', () => {
  /** The color of the picture's left half, and of its right half: jsdom draws nothing itself. */
  let halves: number[][];
  const base = '/api/workspaces/ws-1/games/g-1';

  beforeEach(() => {
    stubObjectUrls();
    const data = () =>
      Array.from({ length: 64 * 48 }, (_, i) => [...halves[i % 64 < 40 ? 0 : 1], 255]).flat();
    vi.stubGlobal(
      'Image',
      class {
        src = '';
        decode = () => Promise.resolve();
      }
    );
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
      drawImage: vi.fn(),
      getImageData: () => ({ data: data() }),
    } as unknown as RenderingContext);
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  function render(color = '') {
    const fixture = TestBed.createComponent(StudioColorComponent);
    fixture.componentRef.setInput('base', base);
    fixture.componentRef.setInput('title', 'Orbit');
    fixture.componentRef.setInput('color', color);
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    const button = (text: string) =>
      [...element.querySelectorAll('button')].find((b) => b.textContent?.includes(text));
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    return { fixture, element, button, settle, http: TestBed.inject(HttpTestingController) };
  }
  const ready = (id: string, position: number, kind = 'screenshot') => ({
    id,
    kind,
    position,
    status: 'Ready',
    image: testImage(id),
  });

  it('suggests the colors of the first picture, and takes the first until another is picked', async () => {
    const { fixture, element, button, settle, http } = render();
    halves = [
      [200, 90, 20],
      [30, 80, 180],
    ];
    button('Suggest')!.click();
    http
      .expectOne(base + '/media')
      .flush({ items: [ready('m-2', 2), ready('m-1', 1), ready('logo', 0, 'logo')] });
    await Promise.resolve();
    http.expectOne('/api/games/g-1/media/m-1/preview').flush(new Blob(['webp']));
    await settle();
    const colors = [...element.querySelectorAll('[role="group"] button')];
    const names = colors.map((color) => color.getAttribute('aria-label'));
    expect(names).toHaveLength(2);
    expect(fixture.componentInstance.color()).toBe(names[0]);
    (colors[1] as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(fixture.componentInstance.color()).toBe(names[1]);
    expect(element.querySelector('.sample')!.getAttribute('style')).toContain(names[1]);
    button('No color')!.click();
    fixture.detectChanges();
    expect(fixture.componentInstance.color()).toBe('');
    expect(button('No color')).toBeUndefined();
  });

  it('keeps the color, and says why, when the cover has none to give', async () => {
    const { fixture, element, button, settle, http } = render('#112233');
    const said = () => element.querySelector('[role="status"]')!.textContent;
    button('Suggest')!.click();
    http.expectOne(base + '/media').flush({ items: [] });
    await settle();
    expect(said()).toContain('Add a cover first');
    halves = [
      [120, 120, 120],
      [240, 240, 240],
    ];
    button('Suggest')!.click();
    http.expectOne(base + '/media').flush({ items: [ready('m-1', 1)] });
    await Promise.resolve();
    http.expectOne('/api/games/g-1/media/m-1/preview').flush(new Blob(['webp']));
    await settle();
    expect(said()).toContain('no strong color');
    button('Suggest')!.click();
    http.expectOne(base + '/media').error(new ProgressEvent('error'));
    await settle();
    expect(said()).toContain('could not be loaded');
    expect(fixture.componentInstance.color()).toBe('#112233');
  });
});
