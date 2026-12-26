import { TestBed } from '@angular/core/testing';
import { provideTestApp } from '@jagveerllc/platform/testing';
import type { Workspace } from '@/api/types';
import { provideTestInstance } from '@/core/instance.testing';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { PublishingPage } from './publishing.page';

function render(workspace: Partial<Workspace>): HTMLElement {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      provideTestApp(),
      provideTestInstance(),
      provideTestWorkspaces([testWorkspace(workspace)]),
    ],
  });
  const fixture = TestBed.createComponent(PublishingPage);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

const text = (element: HTMLElement, id: string) =>
  element.querySelector(`[data-testid="${id}"]`)?.textContent?.trim();

describe('PublishingPage', () => {
  it('says whether the workspace publishes', () => {
    expect(text(render({ paidThrough: '2030-01-01T00:00:00Z' }), 'publishing')).toContain(
      'This workspace can publish until'
    );
    expect(text(render({ canPublish: false, role: 'Viewer' }), 'publishing')).toContain(
      "Viewers open the team's titles"
    );
  });
});
