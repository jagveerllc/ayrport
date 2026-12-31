import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { StudioPreviewsComponent } from './studio-previews';

const base = '/api/workspaces/ws_1/works/w-1';
const orbit = {
  preview: 'orbit',
  mode: 'challenge',
  title: 'Orbit',
  objective: 'Fly around it',
  seconds: 20,
  shown: true,
};
const song = { preview: 'song', mode: 'excerpt', title: 'Song', seconds: 90, shown: false };

function render({ canEdit = true, inExplore = true, release = 'r-1' } = {}) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideTestInstance(),
      provideStubAuth(new StubAuthProvider().signIn()),
    ],
  });
  const fixture = TestBed.createComponent(StudioPreviewsComponent);
  const given = { base, workId: 'w-1', workTitle: 'Moon base', release, canEdit, inExplore };
  for (const [name, value] of Object.entries(given)) fixture.componentRef.setInput(name, value);
  fixture.detectChanges();
  const element = fixture.nativeElement as HTMLElement;
  return {
    element,
    fixture,
    http: TestBed.inject(HttpTestingController),
    settle: async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    },
    rows: () =>
      [...element.querySelectorAll('li')].map((li) =>
        [...li.querySelectorAll('p')].map((p) => p.textContent!.replace(/\s+/g, ' ').trim())
      ),
  };
}

describe('StudioPreviewsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('lists the previews of the version, and leads to those that Explore has', async () => {
    const { element, http, rows, settle, fixture } = render();
    http.expectOne(`${base}/previews?release=r-1`).flush([orbit, song]);
    await settle();
    expect(rows()).toEqual([
      ['Orbit', 'Fly around it', 'Challenge · 20 seconds · orbit'],
      ['Song', 'Excerpt · 90 seconds · song'],
    ]);
    const links = [...element.querySelectorAll('a')].map((link) => link.getAttribute('href'));
    expect(links).toEqual(['/explore?work=w-1&preview=orbit']);

    fixture.componentRef.setInput('release', 'r-2');
    fixture.detectChanges();
    http.expectOne(`${base}/previews?release=r-2`).flush([]);
    await settle();
    expect(element.textContent).toContain('This version has none.');
  });

  it('turns one off and on, and takes that back when it isn’t saved', async () => {
    const { element, fixture, http, settle } = render();
    http.expectOne(`${base}/previews?release=r-1`).flush([orbit]);
    await settle();
    const box = element.querySelector<HTMLInputElement>('input[type="checkbox"]')!;
    box.click();
    const off = http.expectOne({ method: 'PUT', url: `${base}/previews/orbit?release=r-1` });
    expect(off.request.body).toEqual({ shown: false });
    off.flush(null);
    await settle();
    expect(element.querySelector('a')).toBeNull();
    box.click();
    fixture.detectChanges();
    http
      .expectOne({ method: 'PUT', url: `${base}/previews/orbit?release=r-1` })
      .flush(null, { status: 503, statusText: 'Busy' });
    await settle();
    expect(box.checked).toBe(false);
    expect(element.querySelector('[role="alert"]')).not.toBeNull();
  });

  it('tries one as its maker’s own test', async () => {
    const { element, http, settle } = render();
    http.expectOne(`${base}/previews?release=r-1`).flush([orbit]);
    await settle();
    [...element.querySelectorAll('button')]
      .find((button) => button.textContent!.includes('Try it'))!
      .click();
    await settle();
    const launch = await vi.waitFor(() => http.expectOne('/api/works/w-1/launch'));
    expect(launch.request.body).toMatchObject({ preview: 'orbit', test: true, release: 'r-1' });
    expect(element.querySelector('[role="dialog"]')!.textContent).toContain('Fly around it');
  });

  it('only shows them to who can’t change the title', async () => {
    const { element, http, settle } = render({ canEdit: false, inExplore: false });
    http.expectOne(`${base}/previews?release=r-1`).flush([orbit]);
    await settle();
    expect(element.textContent).toContain('Orbit');
    expect(element.querySelector('button, input, a')).toBeNull();
  });
});
