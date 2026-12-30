import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { inlineErrors } from '@jagveerllc/platform/http';
import { Instance } from '@/core/instance';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { CreatorTools } from './creator-tools';
import { StudioDraftComponent } from './studio-draft';
import { StudioPlanComponent, type WorkspaceUsage } from './studio-plan';
import { StudioTitles } from './studio-titles';

/** `/w/:slug`: the current workspace's titles, its plan and a new draft (the creator studio). */
@Component({
  selector: 'app-studio',
  imports: [CreatorTools, RouterLink, StudioDraftComponent, StudioPlanComponent, StudioTitles],
  template: `
    <section class="page wrap-anywhere">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <h1 class="page-title">Creator studio</h1>
        @if (canCreate()) {
          <button
            type="button"
            class="btn btn-primary min-h-11 max-sm:px-2 lg:hidden"
            aria-controls="new-game"
            (click)="draft()?.focus()"
          >
            <span aria-hidden="true">+</span> Create
          </button>
        }
      </div>
      @if (workspaces.current(); as current) {
        <p class="mt-2 text-sm text-fg-3">
          <strong class="font-medium text-fg">{{ current.name }}</strong>
          · {{ current.kind }} · {{ current.role }}
        </p>
        @if (!workspaces.canEdit()) {
          <div class="card mt-8 max-w-2xl">
            <h2 class="section-title">Shared with your team</h2>
            <p class="mt-3 text-fg-2">
              As a Viewer you can open what {{ current.name }} shares with its members. Ask a team
              admin for editing access to publish.
            </p>
            <div class="mt-6 flex flex-wrap gap-2">
              @for (medium of instance.listed; track medium.kind) {
                <a class="btn btn-secondary" [routerLink]="'/' + medium.path">{{ medium.label }}</a>
              }
            </div>
          </div>
        } @else {
          <app-studio-plan
            class="mt-5 block"
            [workspace]="current"
            [usage]="usage()"
            (returned)="load(current.id); titles()?.reload()"
          />
          @if (usageError()) {
            <p class="mt-6 text-sm text-fg-3">Workspace usage is temporarily unavailable.</p>
          }
          <div class="mt-6 grid gap-8 lg:grid-cols-[minmax(0,1fr)_minmax(20rem,0.8fr)]">
            <app-studio-titles
              [workspace]="current"
              [canCreate]="canCreate()"
              [searchable]="usageError() || !!usage()?.games"
            />
            <div class="grid h-fit min-w-0 gap-6">
              @if (canCreate()) {
                <!-- A new workspace starts an empty form. -->
                @for (workspace of [current]; track workspace.id) {
                  <app-studio-draft [workspace]="workspace" [kinds]="kinds" />
                }
              }
              @if (workspaces.canPublish() && !kinds.length) {
                <p class="card text-sm text-fg-2">
                  New titles are paused on this Ayrport. You can still open your existing titles.
                </p>
              }
              <app-creator-tools />
            </div>
          </div>
        }
      }
    </section>
  `,
})
export class StudioPage {
  protected readonly draft = viewChild(StudioDraftComponent);
  protected readonly titles = viewChild(StudioTitles);
  protected readonly hasEdits = () => this.draft()?.hasEdits() === true;

  protected readonly instance = inject(Instance);
  /** What can be started here. */
  protected readonly kinds = this.instance.publishable;

  private readonly http = inject(HttpClient);
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly usage = signal<WorkspaceUsage | null>(null);
  protected readonly usageError = signal(false);
  protected readonly canCreate = computed(
    () => this.workspaces.canEdit() && this.workspaces.canPublish() && this.kinds.length > 0
  );
  private read = 0;

  constructor() {
    trackUnsavedChanges(() => this.hasEdits());
    effect(() => {
      const workspace = this.workspaces.current();
      if (this.workspaces.status() === 'ready' && workspace && this.workspaces.canEdit()) {
        this.usage.set(null);
        this.load(workspace.id);
      }
    });
  }

  /** What the workspace uses. */
  protected load(workspaceId: string): void {
    const read = ++this.read;
    this.usageError.set(false);
    this.http
      .get<WorkspaceUsage>(
        `/api/workspaces/${encodeURIComponent(workspaceId)}/usage`,
        inlineErrors()
      )
      .subscribe({
        next: (usage) => read === this.read && this.usage.set(usage),
        error: () => {
          if (read !== this.read) return;
          this.usage.set(null);
          this.usageError.set(true);
        },
      });
  }
}
