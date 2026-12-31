import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { WorkLogoComponent } from './work-logo';
import type { MediaImage } from './work-media';
import { stubObjectUrls, testImage } from './media.testing';

describe('WorkLogoComponent', () => {
  beforeEach(() => {
    stubObjectUrls();
    TestBed.configureTestingModule({
      imports: [WorkLogoComponent],
      providers: [provideTestInstance(), provideHttpClient(), provideHttpClientTesting()],
    });
  });

  function render(logo: MediaImage | null) {
    const fixture = TestBed.createComponent(WorkLogoComponent);
    fixture.componentRef.setInput('title', 'Space rocks forever');
    fixture.componentRef.setInput('logo', logo);
    fixture.detectChanges();
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  it("shows the game's initials without a logo", () => {
    const { element } = render(null);
    const initials = element.querySelector('[role="img"]')!;
    expect(initials.textContent).toBe('SR');
    expect(initials.getAttribute('aria-label')).toBe('Logo of Space rocks forever');
    expect(element.querySelector('img')).toBeNull();
  });

  it('shows an uploaded public logo with its alt text and size', () => {
    const { element } = render(testImage('logo-1', { kind: 'logo', altText: 'A ringed planet' }));
    const image = element.querySelector('img')!;
    expect(image.getAttribute('src')).toBe('/api/works/g-1/media/logo-1/full');
    expect(image.alt).toBe('A ringed planet');
    expect(image.getAttribute('width')).toBe('512');
  });

  it('fetches a private logo with credentials and falls back to initials if it fails', () => {
    const { fixture, element } = render(testImage('logo-2', { kind: 'logo', public: false }));
    TestBed.inject(HttpTestingController)
      .expectOne('/api/works/g-1/media/logo-2/full')
      .flush(null, { status: 404, statusText: 'Not Found' });
    fixture.detectChanges();
    expect(element.querySelector('img')).toBeNull();
    expect(element.querySelector('[role="img"]')!.textContent).toBe('SR');
  });
});
