import { Component, inject } from '@angular/core';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import type { Workspace } from '@/api/types';
import { formatDate } from '@jagveerllc/platform/i18n';

/** `/w/:slug/settings/publishing`: whether the workspace may publish, and until when. */
@Component({
  selector: 'app-publishing-page',
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title" i18n>Publishing</h1>
          <p class="page-subtitle">{{ workspaces.current()?.name }}</p>
        </div>
      </div>

      @if (workspaces.current(); as current) {
        <section class="card" data-testid="publishing">
          <span class="badge" [class.badge-success]="current.canPublish">
            @if (current.canPublish) {
              <ng-container i18n>Can publish</ng-container>
            } @else {
              <ng-container i18n>Not publishing</ng-container>
            }
          </span>
          <p class="mt-3 text-sm text-fg-2">{{ publishingText(current) }}</p>
          @if (workspaces.accountUrl('upgrade'); as href) {
            <a
              [href]="href"
              class="btn mt-5"
              [class.btn-secondary]="current.canPublish"
              [class.btn-primary]="!current.canPublish"
            >
              @if (current.canPublish) {
                <ng-container i18n>Change plan</ng-container>
              } @else {
                <ng-container i18n>Upgrade</ng-container>
              }
            </a>
          }
        </section>
      }
    </div>
  `,
})
export class PublishingPage {
  readonly workspaces = inject(WorkspaceService);

  publishingText(workspace: Workspace): string {
    if (workspace.canPublish) {
      return workspace.paidThrough
        ? $localize`This workspace can publish until ${formatDate(workspace.paidThrough)}:paidThrough:, when its plan renews or ends.`
        : $localize`This workspace can publish, with no end date.`;
    }
    if (workspace.role === 'Viewer') {
      return $localize`Viewers open the team's titles but don't publish.`;
    }
    return $localize`This workspace's plan doesn't include publishing. Opening public titles needs no plan.`;
  }
}
