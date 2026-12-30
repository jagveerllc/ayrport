import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { StudioKeysPage } from './api-keys.page';

async function render(...workspaces: ReturnType<typeof testWorkspace>[]) {
  TestBed.configureTestingModule({
    imports: [StudioKeysPage],
    providers: [
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideTestInstance(),
      provideStubAuth(new StubAuthProvider().signIn()),
      provideTestWorkspaces(workspaces),
    ],
  });
  const fixture = TestBed.createComponent(StudioKeysPage);
  const page = fixture.nativeElement as HTMLElement;
  const http = TestBed.inject(HttpTestingController);
  fixture.detectChanges();
  await fixture.whenStable();
  http
    .expectOne({ method: 'GET', url: `/api/workspaces/${workspaces[0].slug}/api-keys` })
    .flush({ items: [] });
  await fixture.whenStable();
  const find = <T extends HTMLElement>(id: string) =>
    page.querySelector<T>(`[data-testid="${id}"]`)!;
  find('new-api-key').click();
  await fixture.whenStable();
  return { http, page, find, fixture };
}

describe('StudioKeysPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('makes a key for uploading in the chosen workspace', async () => {
    const { page, find, http } = await render(testWorkspace());
    expect(page.textContent).not.toContain('require editor access');
    expect(page.textContent).not.toContain('collections');
    const name = find<HTMLInputElement>('api-key-name');
    name.value = 'Build pipeline';
    name.dispatchEvent(new Event('input'));
    expect(find<HTMLInputElement>('api-key-permission-ayrport.project').checked).toBe(false);
    find('api-key-permission-ayrport.write').click();
    find('create-api-key').click();
    const create = http.expectOne({ method: 'POST', url: '/api/workspaces/arcade/api-keys' });
    expect(create.request.body).toEqual({
      name: 'Build pipeline',
      scopes: ['ayrport.read', 'ayrport.write'],
      expiresInDays: 90,
    });
  });

  it('says that a key of the Personal workspace reaches the collections', async () => {
    const { page } = await render(testWorkspace({ kind: 'Personal' }));
    expect(page.textContent).toContain('also reads your collections');
  });

  it.each([
    ['a Viewer', testWorkspace({ role: 'Viewer' })],
    ['a workspace that cannot publish', testWorkspace({ canPublish: false })],
  ])('offers only Read for %s', async (_, workspace) => {
    const { page, find } = await render(workspace);
    expect(page.textContent).toContain('require editor access and a workspace that can publish');
    expect(find<HTMLInputElement>('api-key-permission-ayrport.write').disabled).toBe(true);
    expect(find<HTMLInputElement>('api-key-permission-ayrport.project').disabled).toBe(true);
    expect(find<HTMLInputElement>('api-key-permission-ayrport.publish').disabled).toBe(true);
  });
});
