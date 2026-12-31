import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { MediaSrcDirective, kindLabel, thumbnail } from './work-media';
import { provideTestInstance } from '@/core/instance.testing';
import { stubObjectUrls, testImage } from './media.testing';

@Component({
  imports: [MediaSrcDirective],
  template: `
    @if (shown()) {
      <img
        [appMediaSrc]="url()"
        [mediaPublic]="isPublic()"
        [mediaNear]="near()"
        alt="A test"
        (mediaError)="errors.set(errors() + 1)"
      />
    }
  `,
})
class HostComponent {
  readonly url = signal<string | null>('/api/works/g-1/media/m-1/thumb');
  readonly isPublic = signal(false);
  readonly shown = signal(true);
  readonly near = signal(false);
  readonly errors = signal(0);
}

describe('MediaSrcDirective', () => {
  let urls: ReturnType<typeof stubObjectUrls>;

  beforeEach(() => {
    urls = stubObjectUrls();
    TestBed.configureTestingModule({
      imports: [HostComponent],
      providers: [provideTestInstance(), provideHttpClient(), provideHttpClientTesting()],
    });
  });

  afterEach(() => TestBed.inject(HttpTestingController).verify());

  function render() {
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    const image = () => (fixture.nativeElement as HTMLElement).querySelector('img');
    return { fixture, host: fixture.componentInstance, image };
  }

  it('uses a public URL as a plain src, with no request of its own', () => {
    const fixture = TestBed.createComponent(HostComponent);
    fixture.componentInstance.isPublic.set(true);
    fixture.detectChanges();

    const image = (fixture.nativeElement as HTMLElement).querySelector('img')!;
    expect(image.getAttribute('src')).toBe('/api/works/g-1/media/m-1/thumb');
    expect(urls.created).toEqual([]);
  });

  it('asks for a picture in a list once it is near the screen', () => {
    let meet: IntersectionObserverCallback = () => undefined;
    const observer = { observe: vi.fn(), unobserve: vi.fn() };
    vi.stubGlobal(
      'IntersectionObserver',
      vi.fn(function (callback: IntersectionObserverCallback) {
        meet = callback;
        return observer;
      })
    );
    const fixture = TestBed.createComponent(HostComponent);
    fixture.componentInstance.near.set(true);
    fixture.detectChanges();
    const image = (fixture.nativeElement as HTMLElement).querySelector('img')!;
    const http = TestBed.inject(HttpTestingController);
    const come = (isIntersecting: boolean) => {
      meet(
        [{ target: image, isIntersecting } as unknown as IntersectionObserverEntry],
        observer as unknown as IntersectionObserver
      );
      fixture.detectChanges();
    };
    come(false);
    http.expectNone('/api/works/g-1/media/m-1/thumb');
    come(true);
    http.expectOne('/api/works/g-1/media/m-1/thumb').flush(new Blob());
    expect(image.getAttribute('src')).toBe('blob:media-1');
    expect(observer.unobserve).toHaveBeenCalledWith(image);
    vi.unstubAllGlobals();
  });

  it('requires an authorized request for formerly public images on a closed instance', () => {
    TestBed.configureTestingModule({
      providers: [provideTestInstance({ customization: { features: { publicAccess: false } } })],
    });
    const fixture = TestBed.createComponent(HostComponent);
    fixture.componentInstance.isPublic.set(true);
    fixture.detectChanges();
    const image = (fixture.nativeElement as HTMLElement).querySelector('img')!;
    expect(image.hasAttribute('src')).toBe(false);
    TestBed.inject(HttpTestingController)
      .expectOne('/api/works/g-1/media/m-1/thumb')
      .flush(new Blob(['webp']));
    expect(image.getAttribute('src')).toBe('blob:media-1');
  });

  it('fetches private media through HttpClient and shows it from a blob URL it revokes later', () => {
    const { fixture, host, image } = render();
    const http = TestBed.inject(HttpTestingController);
    expect(image()!.hasAttribute('src')).toBe(false);

    const request = http.expectOne('/api/works/g-1/media/m-1/thumb');
    expect(request.request.responseType).toBe('blob');
    request.flush(new Blob(['webp'], { type: 'image/webp' }));
    expect(image()!.getAttribute('src')).toBe('blob:media-1');

    host.url.set('/api/works/g-1/media/m-2/thumb');
    fixture.detectChanges();
    http.expectOne('/api/works/g-1/media/m-2/thumb').flush(new Blob(['webp']));
    expect(image()!.getAttribute('src')).toBe('blob:media-2');
    expect(urls.revoked).toEqual(['blob:media-1']);

    host.shown.set(false);
    fixture.detectChanges();
    expect(urls.revoked).toEqual(['blob:media-1', 'blob:media-2']);
  });

  it('reports a failed load so the caller can show its fallback', () => {
    const { fixture, host } = render();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/works/g-1/media/m-1/thumb')
      .flush(null, { status: 404, statusText: 'Not Found' });
    fixture.detectChanges();
    expect(host.errors()).toBe(1);
  });

  it('clears the image when there is no URL', () => {
    const { fixture, host, image } = render();
    TestBed.inject(HttpTestingController).expectOne('/api/works/g-1/media/m-1/thumb');
    host.url.set(null);
    fixture.detectChanges();
    expect(image()!.hasAttribute('src')).toBe(false);
  });
});

describe('game media helpers', () => {
  it('picks the thumbnail, then the preview, then the full rendition', () => {
    expect(thumbnail(testImage('m-1')).url).toBe('/api/works/g-1/media/m-1/thumb');
    expect(thumbnail(testImage('logo', { kind: 'logo' })).url).toBe(
      '/api/works/g-1/media/logo/full'
    );
  });

  it('labels each kind', () => {
    expect(kindLabel('screenshot')).toBe('Gameplay screenshot');
    expect(kindLabel('illustration')).toBe('Illustration');
    expect(kindLabel('logo')).toBe('Logo');
  });
});
