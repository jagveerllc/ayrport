import { Component, OnDestroy, computed, input, signal } from '@angular/core';

interface Unlock {
  id: string;
  title?: string;
}

const SHOWN_MS = 4_000;

/** A first unlock, by the title in the work's file, over the work's bottom edge for a few seconds. */
@Component({
  selector: 'app-achievement-notice',
  host: {
    class: 'player-notice pointer-events-none absolute inset-x-0 z-10 flex justify-center px-4',
    'aria-live': 'polite',
    'aria-atomic': 'true',
  },
  template: `
    @if (unlock(); as notice) {
      <p
        class="max-w-full truncate rounded-full bg-(--inverse) px-5 py-2.5 text-sm text-(--on-inverse)"
        data-testid="achievement-notice"
      >
        <ng-container i18n>Achievement unlocked:</ng-container>&ngsp;
        <strong
          ><bdi [attr.lang]="language()">{{ notice.title }}</bdi></strong
        >
      </p>
    }
  `,
})
export class AchievementNotice implements OnDestroy {
  /** The language of the work's file. */
  readonly language = input<string | null>();
  /** Oldest first, the first on screen. */
  private readonly waiting = signal<Unlock[]>([]);
  protected readonly unlock = computed(() => this.waiting()[0] ?? null);
  private timer: ReturnType<typeof setTimeout> | null = null;

  /** At most a few wait. */
  show(achievement: Unlock): void {
    if (this.waiting().length >= 5) return;
    this.waiting.update((queue) => [...queue, achievement]);
    if (!this.timer) this.next();
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
  }

  private next(): void {
    this.timer = setTimeout(() => {
      this.waiting.update((queue) => queue.slice(1));
      this.timer = null;
      if (this.waiting().length > 0) this.next();
    }, SHOWN_MS);
  }
}
