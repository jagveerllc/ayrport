import {
  type EnvironmentProviders,
  inject,
  makeEnvironmentProviders,
  provideEnvironmentInitializer,
} from '@angular/core';
import { Workspaces } from '@jagveerllc/platform/shell';
import { testWorkspace as sharedWorkspace } from '@jagveerllc/platform/testing';
import type { Workspace } from '@/api/types';
import { WorkspaceService } from './workspace.service';

/** A team workspace where the person is Owner and may publish. */
export function testWorkspace(overrides: Partial<Omit<Workspace, 'entitlements'>> = {}): Workspace {
  return sharedWorkspace<Workspace>({
    id: 'ws-1',
    externalId: overrides.id ?? 'ws-1',
    slug: 'arcade',
    name: 'Arcade',
    kind: 'Team',
    role: 'Owner',
    canPublish: true,
    paidThrough: null,
    ...overrides,
  });
}

/** Makes `workspaces[0]` (or the given slug) the current workspace without any request. */
export function provideTestWorkspaces(
  workspaces: Workspace[] = [testWorkspace()],
  currentSlug = workspaces[0]?.slug
): EnvironmentProviders {
  return makeEnvironmentProviders([
    { provide: Workspaces, useExisting: WorkspaceService },
    provideEnvironmentInitializer(() => {
      const service = inject(WorkspaceService);
      service.setWorkspaces(workspaces);
      if (currentSlug) service.select(currentSlug);
    }),
  ]);
}
