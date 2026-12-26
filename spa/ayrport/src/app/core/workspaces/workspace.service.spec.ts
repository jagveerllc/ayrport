import { TestBed } from '@angular/core/testing';
import { provideTestApp } from '@jagveerllc/platform/testing';
import { WorkspaceService } from './workspace.service';
import { testWorkspace } from './workspace.testing';

describe('WorkspaceService', () => {
  it('publishes only when the server says the current workspace can', () => {
    TestBed.configureTestingModule({ providers: [provideTestApp()] });
    const service = TestBed.inject(WorkspaceService);
    service.setWorkspaces([
      testWorkspace({ id: 'p', slug: 'ada', kind: 'Personal' }),
      testWorkspace({ canPublish: false }),
    ]);

    expect(service.canPublish()).toBe(false);
    service.select('ada');
    expect(service.canPublish()).toBe(true);
    service.select('arcade');
    expect(service.canPublish()).toBe(false);
  });
});
