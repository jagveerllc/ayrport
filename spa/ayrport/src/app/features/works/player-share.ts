import { Component, computed, inject, input, signal } from '@angular/core';
import { BrowserActions } from '@jagveerllc/platform/measurement';
import { LinkSharing } from '@jagveerllc/platform/ui';
import { type WorkView, workPath } from './work-view';

/** Shares the link of the work that is being played. On a phone it is only an icon. */
@Component({
  selector: 'app-player-share',
  host: { class: 'contents' },
  template: `
    <button
      type="button"
      class="btn btn-ghost min-h-11"
      [attr.aria-label]="label()"
      (click)="share()"
      data-testid="share"
    >
      <svg
        width="18"
        height="18"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="1.8"
        stroke-linecap="round"
        stroke-linejoin="round"
        aria-hidden="true"
      >
        @if (copied()) {
          <path d="m5 13 4 4L19 7" />
        } @else {
          <path d="M12 15V3M8 7l4-4 4 4M8 11H6v10h12V11h-2" />
        }
      </svg>
      <span class="player-label">{{ label() }}</span>
    </button>
    <span class="sr-only" role="status">{{ copied() ? label() : '' }}</span>
  `,
})
export class PlayerShare {
  private readonly browserActions = inject(BrowserActions);
  private readonly sharing = inject(LinkSharing);
  readonly work = input.required<WorkView>();
  protected readonly copied = signal(false);
  protected readonly label = computed(() =>
    this.copied() ? $localize`Link copied` : $localize`Share`
  );

  protected async share(): Promise<void> {
    const work = this.work();
    const shared = await this.sharing.share({ title: work.title, url: workPath(work) });
    if (shared !== 'copied') return;
    this.browserActions.count('title_shared');
    this.copied.set(true);
    setTimeout(() => this.copied.set(false), 2000);
  }
}
