import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { CollectionsPage } from './collections.page';

describe('CollectionsPage', () => {
  const card = (id: string) => ({ id, kind: 'poem', title: `Title ${id}`, description: '' });
  const collection = (items: number) => ({
    id: 'c-1',
    title: 'Sea poems',
    introduction: '',
    mine: true,
    hidden: false,
    visibility: 'private',
    maker: null,
    revision: 1,
    coverId: null,
    items: Array.from({ length: items }, (_, i) => ({ work: card(String(i)), note: '' })),
  });

  async function render(add?: string) {
    const params = convertToParamMap({ id: 'c-1' });
    const query = convertToParamMap(add ? { add } : {});
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideTestInstance(),
        provideStubAuth(new StubAuthProvider().signIn()),
        {
          provide: ActivatedRoute,
          useValue: {
            paramMap: of(params),
            queryParamMap: of(query),
            snapshot: { paramMap: params, queryParamMap: query },
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(CollectionsPage);
    const http = TestBed.inject(HttpTestingController);
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    fixture.detectChanges();
    http.expectOne('/api/bookmarks').flush([]);
    if (add) http.expectOne('/api/works/resolve').flush([card(add)]);
    await settle();
    return { element: fixture.nativeElement as HTMLElement, http, settle };
  }

  it('says that a collection is full instead of leaving out the title', async () => {
    const { element, http, settle } = await render('new');
    http.expectOne('/api/collections/c-1').flush(collection(100));
    await settle();
    expect(element.querySelector('[role="status"]')?.textContent).toContain('up to 100 titles');
    expect(element.querySelectorAll('.rows > li')).toHaveLength(100);
    [...element.querySelectorAll('button')].find((b) => b.textContent.trim() === 'Remove')!.click();
    await settle();
    expect(element.querySelectorAll('.rows > li')).toHaveLength(99);
  });

  it('offers another try when it did not load, and none when it is not there', async () => {
    const { element, http, settle } = await render();
    http.expectOne('/api/collections/c-1').error(new ProgressEvent('error'));
    await settle();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('Could not load');
    expect(element.textContent).not.toContain('withdrawn');
    element.querySelector<HTMLButtonElement>('app-load-error button')!.click();
    http
      .expectOne('/api/collections/c-1')
      .flush({ code: 'not-found' }, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(element.querySelector('app-load-error')).toBeNull();
    expect(element.querySelector('[role="status"]')?.textContent).toContain('withdrawn');
  });
});
