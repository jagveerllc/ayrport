import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { TeamWorks } from './team-works';

describe('What a Team shares with its members', () => {
  const card = (id: string, kind = 'game') => ({ id, kind, title: `Title ${id}`, description: '' });

  function render(inputs: Record<string, unknown> = {}) {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideTestInstance({ labels: testLabels }),
        provideStubAuth(new StubAuthProvider().signIn()),
        provideTestWorkspaces([
          testWorkspace(),
          testWorkspace({ id: 'personal', slug: 'me', kind: 'Personal' }),
        ]),
      ],
    });
    const fixture = TestBed.createComponent(TeamWorks);
    for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    return { fixture, element, settle, http: TestBed.inject(HttpTestingController) };
  }

  it('links to each title by its kind, and opens the rest of the list on request', async () => {
    const { element, settle, http } = render();
    const kinds = ['game', 'game', 'game', 'game', 'game', 'game', 'game'];
    http
      .expectOne('/api/workspaces/ws-1/team-works')
      .flush({ items: kinds.map((kind, i) => card(String(i), kind)), nextCursor: 'p2' });
    await settle();
    const links = () => [...element.querySelectorAll('a')].map((a) => a.getAttribute('href'));
    expect(element.querySelector('h2')?.textContent).toContain('Shared with Arcade');
    const first = [
      '/artifacts/0',
      '/artifacts/1',
      '/artifacts/2',
      '/artifacts/3',
      '/artifacts/4',
      '/artifacts/5',
    ];
    expect(links()).toEqual(first);
    expect(element.textContent).toContain('Artifact');
    element.querySelector('button')!.click();
    await settle();
    expect(links()).toHaveLength(7);
    element.querySelector<HTMLButtonElement>('app-load-more button')!.click();
    http
      .expectOne('/api/workspaces/ws-1/team-works?cursor=p2')
      .flush({ items: [card('7')], nextCursor: null });
    await settle();
    expect(links()).toHaveLength(8);
    http.verify();
  });

  it('takes the page’s kind and search, and shows nothing without a match or a Team', async () => {
    const { fixture, element, settle, http } = render({ kind: 'game', query: { q: 'sea' } });
    http
      .expectOne('/api/workspaces/ws-1/team-works?q=sea&kind=game')
      .flush({ items: [], nextCursor: null });
    await settle();
    expect(element.querySelector('section')).toBeNull();
    // The same search again reads nothing.
    fixture.componentRef.setInput('query', { q: 'sea' });
    await settle();
    http.verify();
    fixture.componentRef.setInput('query', {});
    fixture.detectChanges();
    http
      .expectOne('/api/workspaces/ws-1/team-works?kind=game')
      .flush({ items: [card('a')], nextCursor: null });
    await settle();
    expect(element.querySelectorAll('a')).toHaveLength(1);
    TestBed.inject(WorkspaceService).select('me');
    await settle();
    expect(element.querySelector('section')).toBeNull();
    http.verify();
  });
});
