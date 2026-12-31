import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HiddenNotice } from '@jagveerllc/platform/accounts';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { LimitMeter, LimitNotice } from '@jagveerllc/platform/shell';
import { ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { Workspace } from '@/api/types';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { formatSize, MIB } from '@/shared/utils/format-size';

export interface WorkspaceUsage {
  works: number;
  publishedWorks: number;
  /** Those that went offline with the plan and can go straight back. */
  offlineWorks: number;
  retainedBytes: number;
  deliveredBytesThisMonth: number;
  limits: Record<string, number | null>;
  paidThrough: string | null;
  /** A moderator hid everything the workspace makes public. */
  hidden: boolean;
}

/** What the workspace's plan allows and how much of it is used, or what a plan would bring. */
@Component({
  selector: 'app-studio-plan',
  imports: [HiddenNotice, LimitMeter, LimitNotice, RouterLink],
  template: `
    @if (usage()?.hidden) {
      <app-hidden-notice class="mb-5">
        Nobody else can see what this workspace published for everyone, and nothing new can go
        public. Titles shared with named people{{
          workspace().kind === 'Team' ? ' or the team' : ''
        }}
        still open.
      </app-hidden-notice>
    }
    @if (!workspace().canPublish) {
      <div class="card max-w-2xl" data-testid="cannot-publish">
        <h2 class="section-title">
          {{ waiting() ? 'Your titles are offline' : "This workspace can't publish yet" }}
        </h2>
        <p class="mt-3 text-fg-2">
          @if (waiting()) {
            This workspace’s plan no longer includes publishing. Your titles, their versions and
            players’ progress are kept, and you can put everything back in one step when it does
            again.
          } @else {
            This workspace’s plan doesn't include publishing. A plan that does also sets how many
            titles you can have, how large a version can be and how much people can download each
            month.
          }
        </p>
        @if (workspaces.accountUrl('upgrade'); as href) {
          <a class="btn btn-primary mt-6" [href]="href">Upgrade</a>
        }
      </div>
    } @else {
      @if (waiting()) {
        <div class="notice notice-info mb-5 flex-col items-start" data-testid="titles-to-return">
          <p>
            <strong
              >{{ waiting() === 1 ? 'One title' : waiting() + ' titles' }} went offline when the
              plan ended.</strong
            >
            @if (!fits()) {
              Your plan has room for {{ limit('published_games') }} live
              {{ limit('published_games') === 1 ? 'title' : 'titles' }}. Open the ones you want back
              and publish them.
              <a class="link" routerLink="." [queryParams]="{ state: 'Offline' }"
                >Show what is offline</a
              >
            }
          </p>
          @if (fits()) {
            <button
              type="button"
              class="btn btn-primary"
              [disabled]="returning()"
              (click)="putBack()"
            >
              {{
                returning()
                  ? 'Putting back…'
                  : waiting() === 1
                    ? 'Put it back'
                    : 'Put all ' + waiting() + ' back'
              }}
            </button>
          }
          @if (error()) {
            <p class="text-danger-fg" role="alert">{{ error() }}</p>
          }
        </div>
      }
      @if (usage(); as used) {
        <div class="card max-sm:p-4" data-testid="usage">
          <h2 class="card-title">Workspace usage</h2>
          <div class="mt-3 grid gap-x-8 gap-y-4 sm:grid-cols-2">
            <app-limit-meter label="Titles" [used]="used.works" [limit]="limit('games')" />
            <app-limit-meter
              label="Published"
              [used]="used.publishedWorks"
              [limit]="limit('published_games')"
            />
            <app-limit-meter
              label="Storage"
              [used]="used.retainedBytes"
              [limit]="bytes('retained_bytes_mb')"
              [format]="size"
            />
            <app-limit-meter
              label="Downloads this month"
              [used]="used.deliveredBytesThisMonth"
              [limit]="bytes('monthly_delivery_mb')"
              [format]="size"
            />
          </div>
          @if (bytes('upload_bytes_mb'); as most) {
            <p class="mt-4 text-xs text-fg-3">Each upload can be up to {{ size(most) }}.</p>
          }
          <app-limit-notice
            class="mt-4"
            what="of downloads"
            [used]="used.deliveredBytesThisMonth"
            [limit]="bytes('monthly_delivery_mb')"
            [format]="size"
          />
          @if (downloadsRunOut()) {
            <p class="mt-2 text-xs text-fg-3">
              At the limit your titles’ pages stay up, and other people can play again on the first
              of next month.
            </p>
          }
          @if (over()) {
            <p class="mt-4 text-sm text-warning-fg" role="status" data-testid="over-plan">
              This workspace holds more than its plan has room for. Everything stays, but you can’t
              add titles or versions until it fits. Delete old versions or titles you no longer
              need{{ workspaces.accountUrl('upgrade') ? ', or change the plan' : '' }}.
            </p>
          }
        </div>
      }
    }
  `,
})
export class StudioPlanComponent {
  readonly workspace = input.required<Workspace>();
  readonly usage = input<WorkspaceUsage | null>(null);
  /** Titles are live again. */
  readonly returned = output();

  protected readonly workspaces = inject(WorkspaceService);
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  protected readonly size = formatSize;
  protected readonly waiting = computed(() => this.usage()?.offlineWorks ?? 0);
  protected readonly returning = signal(false);
  protected readonly error = signal('');

  /** A limit without a number is no limit. */
  protected limit(key: string): number | null {
    return this.usage()?.limits[key] ?? null;
  }

  protected bytes(key: string): number | null {
    const mib = this.limit(key);
    return mib === null ? null : mib * MIB;
  }

  /** From here on the shared notice warns too. */
  protected readonly downloadsRunOut = computed(
    () =>
      this.usage()!.deliveredBytesThisMonth >= 0.7 * (this.bytes('monthly_delivery_mb') ?? Infinity)
  );

  protected readonly fits = computed(
    () =>
      this.waiting() <=
      (this.limit('published_games') ?? Infinity) - (this.usage()?.publishedWorks ?? 0)
  );

  protected readonly over = computed(() => {
    const used = this.usage()!;
    return (
      used.works > (this.limit('games') ?? Infinity) ||
      used.retainedBytes > (this.bytes('retained_bytes_mb') ?? Infinity)
    );
  });

  protected async putBack(): Promise<void> {
    if (this.returning()) return;
    this.returning.set(true);
    this.error.set('');
    try {
      const { restored, offline } = await firstValueFrom(
        this.http.post<{ restored: number; offline: number }>(
          `/api/workspaces/${encodeURIComponent(this.workspace().id)}/works/return`,
          null,
          inlineErrors()
        )
      );
      this.toast.success(
        offline
          ? `${restored} back. ${offline} stayed offline. Open them to see why.`
          : 'Your titles are live again.'
      );
      this.returned.emit();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.returning.set(false);
    }
  }
}
