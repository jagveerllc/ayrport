import { Injectable, computed } from '@angular/core';
import { Workspaces } from '@jagveerllc/platform/shell';
import type { Workspace } from '@/api/types';

/** The person's workspaces. Everyone may look at the studio, so what a workspace may publish is a question of its own. */
@Injectable({ providedIn: 'root' })
export class WorkspaceService extends Workspaces<Workspace> {
  override readonly home = '/studio';

  /** The current workspace, when it is a Team. */
  readonly team = computed(() => {
    const workspace = this.current();
    return workspace?.kind === 'Team' ? workspace : null;
  });

  /** Whether the current workspace may publish now. Never for Viewers. */
  readonly canPublish = computed(() => this.current()?.canPublish === true);
}
