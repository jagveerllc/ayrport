import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { inlineErrors } from '@jagveerllc/platform/http';
import { AuthService } from '@jagveerllc/platform/auth';
import type { ExploreCard } from '@/features/explore/explore-card';
import { Icon } from '@/shared/components/icon';
import { formatDuration } from '@/shared/utils/duration';

/** The gamelets shown before all of them are asked for. */
const SHOWN = 6;

/** The short challenges of a game, on its page. */
@Component({
  selector: 'app-gamelets',
  imports: [Icon, RouterLink],
  host: { class: 'block' },
  template: `
    @if (items().length) {
      <section aria-labelledby="gamelets-heading">
        <div class="mb-4 flex flex-wrap items-baseline justify-between gap-2">
          <h2 id="gamelets-heading" class="section-title" i18n>Free previews</h2>
          @if (auth.isAuthenticated() && challenges().length) {
            <span class="text-fg-3" data-testid="gamelets-complete" i18n
              >{{ mastered() }} / {{ challenges().length }} mastered</span
            >
          }
        </div>
        <ul id="published-gamelets" class="rows">
          @for (item of cards(); track item.gameletId) {
            <li class="relative">
              <span class="min-w-0 flex-1 wrap-anywhere">
                <span class="rows-name">{{ item.title }}</span>
                <span class="rows-text">{{ item.objective }}</span>
              </span>
              <span class="shrink-0 text-fg-3 tabular-nums">
                @if (item.completed && challenge(item)) {
                  <span class="block text-right font-semibold text-fg" i18n>Mastered</span>
                }
                {{ time(item.durationSeconds) }}
              </span>
              <a
                class="round after:absolute after:inset-0"
                routerLink="/explore"
                [queryParams]="{ game: gameId(), gamelet: item.gameletId }"
              >
                <app-icon name="play" [size]="15" />
                <span class="sr-only" i18n>Open {{ item.title }}</span>
              </a>
            </li>
          }
        </ul>
        @if (items().length > SHOWN) {
          <button
            type="button"
            class="btn btn-secondary mt-5"
            aria-controls="published-gamelets"
            [attr.aria-expanded]="expanded()"
            (click)="expanded.set(!expanded())"
          >
            @if (expanded()) {
              <ng-container i18n>Show fewer previews</ng-container>
            } @else {
              <ng-container i18n>Show all {{ items().length }} previews</ng-container>
            }
          </button>
        }
      </section>
    }
  `,
})
export class GameletsComponent {
  protected readonly SHOWN = SHOWN;
  readonly gameId = input.required<string>();
  protected readonly auth = inject(AuthService);
  protected readonly time = (seconds: number) => formatDuration(seconds, 'second', 'short');
  private readonly http = inject(HttpClient);
  protected readonly items = signal<ExploreCard[]>([]);
  protected readonly expanded = signal(false);
  protected readonly cards = computed(() =>
    this.expanded() ? this.items() : this.items().slice(0, SHOWN)
  );
  protected readonly challenge = (item: ExploreCard) => item.mode === 'challenge';
  protected readonly challenges = computed(() => this.items().filter(this.challenge));
  protected readonly mastered = computed(
    () => this.challenges().filter((item) => item.completed).length
  );

  constructor() {
    effect((onCleanup) => {
      const game = this.gameId();
      this.auth.userId();
      this.items.set([]);
      this.expanded.set(false);
      const request = this.http
        .get<ExploreCard[]>('/api/games/' + encodeURIComponent(game) + '/gamelets', inlineErrors())
        .subscribe({
          next: (items) => this.items.set(Array.isArray(items) ? items : []),
          error: () => this.items.set([]),
        });
      onCleanup(() => request.unsubscribe());
    });
  }
}
