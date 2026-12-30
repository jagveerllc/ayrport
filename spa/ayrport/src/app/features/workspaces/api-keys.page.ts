import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { type ApiKeyPermission, ApiKeysPage } from '@jagveerllc/platform/accounts';
import { WorkspaceService } from '@/core/workspaces/workspace.service';

/** What an API key can do in Ayrport. The page itself is the one of every app. */
@Component({
  selector: 'app-studio-keys-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ApiKeysPage],
  template: `
    <app-api-keys-page [permissions]="permissions()" example="/api/api-keys/current">
      @if (!canWrite()) {
        <p i18n>Writing and publishing require editor access and a workspace that can publish.</p>
      }
      @if (workspaces.current() && !workspaces.team()) {
        <p i18n>
          A key of your Personal workspace also reads your collections, saves private ones with
          Write, and shares them with Write and Publish.
        </p>
      }
    </app-api-keys-page>
  `,
})
export class StudioKeysPage {
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly canWrite = computed(
    () => this.workspaces.canPublish() && this.workspaces.canEdit()
  );

  protected readonly permissions = computed<ApiKeyPermission[]>(() => {
    const disabled = !this.canWrite();
    return [
      {
        id: 'ayrport.read',
        label: $localize`Read`,
        description: $localize`List titles and check releases and usage within your workspace role.`,
      },
      {
        id: 'ayrport.write',
        label: $localize`Write`,
        description: $localize`Create and edit drafts, upload builds and request previews.`,
        disabled,
      },
      {
        id: 'ayrport.project',
        label: $localize`Project files`,
        description: $localize`Read and edit private Studio project files. Also select Write to grant this access.`,
        disabled,
      },
      {
        id: 'ayrport.publish',
        label: $localize`Publish`,
        description: $localize`Activate releases, change who can open titles and take them online or offline.`,
        disabled,
      },
    ];
  });
}
