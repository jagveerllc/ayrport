import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { DownloadWork } from './download-work';
import type { WorkFile, WorkView } from './work-view';

const work = {
  id: 'w-1',
  slug: 'moon',
  title: 'Moon',
  description: '',
  download: true,
  file: { bytes: 1_500_000 } as WorkFile,
} satisfies WorkView;

function render(given: Partial<WorkView> = {}) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  const fixture = TestBed.createComponent(DownloadWork);
  fixture.componentRef.setInput('work', { ...work, ...given });
  fixture.detectChanges();
  const element = fixture.nativeElement as HTMLElement;
  return {
    element,
    button: element.querySelector('button'),
    http: TestBed.inject(HttpTestingController),
    settle: async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    },
  };
}

describe('DownloadWork', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  it('hands the browser the address and the name of the file', async () => {
    const { button, http, settle } = render();
    const followed: string[][] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement
    ) {
      followed.push([this.getAttribute('href')!, this.download]);
    });
    expect(button!.textContent).toContain('Download, 1.4 MiB');
    button!.click();
    http
      .expectOne({ method: 'POST', url: '/api/works/w-1/downloads' })
      .flush({ address: '/api/downloads/once', name: 'moon-1.0.0.ayr' });
    await settle();
    expect(followed).toEqual([['/api/downloads/once', 'moon-1.0.0.ayr']]);
    expect(button!.disabled).toBe(false);
  });

  it('says when its maker has turned it off meanwhile', async () => {
    const { button, element, http, settle } = render();
    button!.click();
    http
      .expectOne('/api/works/w-1/downloads')
      .flush({ code: 'not-found' }, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('any more');
  });

  it('isn’t there without its maker’s yes', () => {
    expect(render({ download: false }).button).toBeNull();
  });
});
