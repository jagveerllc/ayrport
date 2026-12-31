import {
  Component,
  ElementRef,
  afterNextRender,
  computed,
  inject,
  input,
  output,
} from '@angular/core';
import { ShareButton } from '@jagveerllc/platform/ui';
import { challenge } from './challenge';
import { DailyStreak } from './daily-streak';
import type { ExploreCard } from './explore-card';
import type { PreviewRound } from './preview-frame';
import { formatDuration } from '@/shared/utils/duration';

/** How a round went that was lost, that someone was challenged to, or the day's: the feed waits for them here. */
@Component({
  selector: 'app-round-result',
  imports: [ShareButton],
  host: {
    class: 'absolute inset-0 grid place-items-center overflow-y-auto bg-black/75 p-4 text-white',
    tabindex: '-1',
    role: 'group',
    '[attr.aria-label]': 'name',
    'data-testid': 'round-result',
  },
  template: `
    <div class="grid justify-items-center gap-4 text-center">
      <div role="status">
        <p class="heavy text-5xl">{{ heading() }}</p>
        @if (!won() && card().objective; as objective) {
          <p class="mt-1" [attr.lang]="card().language">{{ objective }}</p>
        }
        @for (line of lines(); track line) {
          <p class="mt-1">{{ line }}</p>
        }
      </div>
      <div class="flex flex-wrap justify-center gap-3">
        @if (won()) {
          @let link = shared();
          <app-share-button
            label="Challenge a friend"
            i18n-label
            buttonClass="btn btn-primary"
            [title]="link.title"
            [text]="link.text"
            [url]="link.url"
          />
        }
        <button
          type="button"
          class="btn"
          [class.btn-primary]="!won()"
          [class.btn-secondary]="won()"
          (click)="again.emit()"
        >
          @if (won()) {
            <ng-container i18n>Play again</ng-container>
          } @else {
            <ng-container i18n>Try again</ng-container>
          }
        </button>
        <button type="button" class="btn btn-secondary" (click)="next.emit()" i18n>Next</button>
      </div>
    </div>
  `,
})
export class RoundResult {
  readonly card = input.required<ExploreCard>();
  readonly round = input.required<PreviewRound>();
  readonly again = output();
  readonly next = output();

  private readonly streak = inject(DailyStreak);
  protected readonly name = $localize`Result`;
  protected readonly won = computed(() => this.round().outcome === 'won');
  protected readonly shared = computed(() => challenge(this.card()));
  protected readonly heading = computed(() => {
    const { outcome, seconds } = this.round();
    if (outcome === 'won') return $localize`You won in ${formatDuration(seconds, 'second')}:time:`;
    return $localize`Round lost`;
  });
  protected readonly lines = computed(() => {
    const { beat, daily } = this.card();
    const lines: string[] = [];
    if (beat) {
      const time = formatDuration(beat, 'second');
      lines.push(
        this.won() && this.round().seconds < beat
          ? $localize`That beats ${time}:time:.`
          : $localize`The time to beat is ${time}:time:.`
      );
    }
    if (daily && this.streak.won(daily)) {
      const days = this.streak.days(daily);
      if (days > 1) lines.push($localize`${formatDuration(days, 'day')}:days: in a row`);
      lines.push($localize`Today’s challenge is done. The next one starts at midnight UTC.`);
    }
    return lines;
  });

  constructor() {
    // Not a button: a key the player was still pressing for the work would press it.
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    afterNextRender(() => host.focus({ preventScroll: true }));
  }
}
