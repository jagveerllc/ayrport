import { Component, input, output } from '@angular/core';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import type { PlayerSaves } from './player-saves';

/** Whether the last progress is saved, and where: in the account, or only on this device. */
@Component({
  selector: 'app-save-badge',
  imports: [RegionDatePipe],
  host: { class: 'contents' },
  template: `
    @let status = saves().status();
    <div
      class="player-save"
      data-testid="save-status"
      [class.font-bold]="status.warning"
      [attr.title]="
        status.detail + (status.updatedAt ? ' ' + (status.updatedAt | regionDate: 'dateTime') : '')
      "
    >
      @if (status.updatedAt) {
        <svg
          viewBox="0 0 24 24"
          width="16"
          height="16"
          fill="none"
          stroke="currentColor"
          stroke-width="1.8"
          aria-hidden="true"
        >
          @if (status.device) {
            <rect x="6" y="2" width="12" height="20" rx="2" />
            <path d="M10 18h4" />
          } @else {
            <path d="M6 19a5 5 0 0 1-.4-10A7 7 0 0 1 19 10a4.5 4.5 0 0 1-.5 9ZM9 13l2 2 4-4" />
          }
        </svg>
      }
      <span>{{ status.label }}</span>
      @if (status.updatedAt) {
        <time [attr.datetime]="status.updatedAt">{{ status.updatedAt | regionDate: 'time' }}</time>
      }
      @if (saves().deviceRevision()) {
        <button type="button" class="underline" (click)="startFresh.emit()" i18n>
          Start fresh
        </button>
      }
    </div>
    <span class="sr-only" aria-live="polite" aria-atomic="true">{{ saves().announcement() }}</span>
  `,
})
export class SaveBadge {
  readonly saves = input.required<PlayerSaves>();
  readonly startFresh = output<void>();
}
