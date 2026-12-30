import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { type ChartColumn, type ChartSeries, ColumnChart } from '@jagveerllc/platform/charts';
import { inlineErrors } from '@jagveerllc/platform/http';
import { formatDate } from '@jagveerllc/platform/i18n';
import { formatCount, formatDuration, type GamePlayStats, PLAY_WORDS } from './play-stats';
import type { StudioGame } from './studio-game';
import { StudioPlayDetails } from './studio-play-details';
import { StudioSalesComponent } from './studio-sales';

/** The windows the studio offers, in days. */
export const PLAY_WINDOWS = [7, 30] as const;
export type PlayWindow = (typeof PLAY_WINDOWS)[number];

/** A title's plays, reads, views or listens in the studio: their figures, and one column for each UTC day. */
@Component({
  selector: 'app-studio-plays',
  imports: [ColumnChart, StudioPlayDetails, StudioSalesComponent],
  template: `
    <section class="card" aria-labelledby="plays-title" data-testid="studio-plays">
      <div class="flex flex-wrap items-center justify-between gap-3">
        <h2 id="plays-title" class="section-title">{{ words().title }}</h2>
        <div class="flex gap-1" role="group" aria-label="Period">
          @for (option of windows; track option) {
            <button
              type="button"
              class="btn btn-sm"
              [class.btn-secondary]="days() === option"
              [class.btn-ghost]="days() !== option"
              [attr.aria-pressed]="days() === option"
              (click)="days.set(option)"
            >
              Last {{ option }} days
            </button>
          }
        </div>
      </div>

      @if (error()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      } @else if (stats(); as current) {
        <div [class.opacity-60]="loading()" class="transition-opacity">
          <dl class="mt-5 grid grid-cols-2 gap-4 sm:grid-cols-4">
            <div>
              <dt class="text-xs text-fg-3">{{ words().title }}</dt>
              <dd class="mt-1 text-2xl font-semibold text-fg" data-testid="plays-total">
                {{ count(current.plays) }}
              </dd>
            </div>
            <div>
              <dt class="text-xs text-fg-3">Signed-in {{ words().people }}</dt>
              <dd class="mt-1 text-2xl font-semibold text-fg" data-testid="plays-players">
                {{ count(current.players) }}
              </dd>
              @if (current.players) {
                <dd class="text-xs text-fg-3" data-testid="plays-returning">
                  {{ count(current.returningPlayers) }} came back on another day
                </dd>
              }
            </div>
            @if (words().time; as time) {
              <div>
                <dt class="text-xs text-fg-3">{{ time }}, median</dt>
                @if (current.playTime; as played) {
                  <dd class="mt-1 text-2xl font-semibold text-fg" data-testid="plays-time">
                    {{ duration(played.medianSeconds * 1000) }}
                  </dd>
                  <dd class="text-xs text-fg-3">
                    {{ duration(played.totalSeconds * 1000) }} altogether
                  </dd>
                } @else {
                  <dd class="mt-1 text-2xl font-semibold text-fg">–</dd>
                }
              </div>
            }
            <div>
              <dt class="text-xs text-fg-3">All-time {{ words().many }}</dt>
              <dd class="mt-1 text-2xl font-semibold text-fg" data-testid="plays-all-time">
                {{ count(current.allTimePlays) }}
              </dd>
            </div>
          </dl>

          <p class="mt-5 mb-2 text-xs text-fg-3">{{ words().title }} per day, UTC</p>
          <app-column-chart
            [label]="words().title + ' per day'"
            columnsName="Day (UTC)"
            [series]="series()"
            [columns]="columns()"
          />
          @if (current.plays === 0) {
            <p class="mt-3 text-sm text-fg-2">
              No {{ words().many }} in the last {{ current.days }} days. {{ words().rule }} Your
              previews don’t count.
            </p>
          } @else {
            <p class="mt-3 text-xs text-fg-3">
              {{ words().rule }} Your previews don’t count. Signed-in {{ words().people }} are
              counted once each over the period. People who aren’t signed in add only to the
              {{ words().many }}.
            </p>
          }

          @if (seller()) {
            <app-studio-sales
              [gameId]="item().id"
              [days]="days()"
              [paid]="!!item().paid"
              [price]="item().price ?? 0"
            />
          }

          @if (kind() === 'game') {
            <div class="mt-5 border-t border-line pt-4" data-testid="plays-load-time">
              <h3 class="text-sm font-medium text-fg">Load time</h3>
              @if (current.loadTime; as load) {
                <dl class="mt-2 grid grid-cols-3 gap-4">
                  <div>
                    <dt class="text-xs text-fg-3">Median</dt>
                    <dd class="mt-1 text-lg font-semibold text-fg" data-testid="load-median">
                      {{ duration(load.medianMilliseconds) }}
                    </dd>
                  </div>
                  <div>
                    <dt class="text-xs text-fg-3">9 in 10 plays within</dt>
                    <dd class="mt-1 text-lg font-semibold text-fg" data-testid="load-slowest-tenth">
                      {{ duration(load.slowestTenthMilliseconds) }}
                    </dd>
                  </div>
                  <div>
                    <dt class="text-xs text-fg-3">Plays measured</dt>
                    <dd class="mt-1 text-lg font-semibold text-fg" data-testid="load-plays">
                      {{ count(load.plays) }}
                    </dd>
                  </div>
                </dl>
                <p class="mt-2 text-xs text-fg-3">
                  From the player starting the game to the game calling
                  <code>Ayrport.game.ready()</code>, over the same days.
                </p>
              } @else {
                <p class="mt-2 text-sm text-fg-2">
                  No load times in the last {{ current.days }} days. Call
                  <code>Ayrport.game.ready()</code> once your game can be played, and Ayrport
                  measures how long each play takes to load.
                </p>
              }
            </div>
          }

          @if (current.releases.length) {
            <app-studio-play-details [stats]="current" [kind]="kind()" />
          }
        </div>
      } @else {
        <p class="mt-4 text-sm text-fg-2" role="status">Loading statistics…</p>
      }
    </section>
  `,
})
export class StudioPlaysComponent {
  private readonly http = inject(HttpClient);

  readonly workspaceId = input.required<string>();
  readonly item = input.required<Pick<StudioGame, 'id' | 'kind' | 'paid' | 'price'>>();
  /** Titles can have a price here, and this person is an owner. */
  readonly seller = input(false);
  private readonly gameId = computed(() => this.item().id);
  protected readonly kind = computed(() => this.item().kind);

  protected readonly windows = PLAY_WINDOWS;
  protected readonly words = computed(() => PLAY_WORDS[this.kind()]);
  /** The chart's columns are the plays. The people behind them are beside, for the readout and the table. */
  protected readonly series = computed<ChartSeries[]>(() => {
    const { many, people } = this.words();
    return [
      { name: many },
      { name: `signed-in ${many}`, aside: true },
      { name: `signed-in ${people}`, aside: true },
    ];
  });
  protected readonly count = formatCount;
  protected readonly duration = formatDuration;

  protected readonly days = signal<PlayWindow>(30);
  protected readonly stats = signal<GamePlayStats | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal('');
  private request = 0;

  protected readonly columns = computed<ChartColumn[]>(() =>
    (this.stats()?.daily ?? []).map((day) => ({
      name: formatDate(day.day, { weekday: 'short', month: 'short', day: 'numeric' }),
      tick: formatDate(day.day, 'monthDay'),
      values: [day.plays, day.signedInPlays, day.players],
    }))
  );

  constructor() {
    effect(() => {
      const [workspaceId, gameId, days] = [this.workspaceId(), this.gameId(), this.days()];
      untracked(() => void this.load(workspaceId, gameId, days));
    });
  }

  private async load(workspaceId: string, gameId: string, days: number): Promise<void> {
    const request = ++this.request;
    this.loading.set(true);
    this.error.set('');
    try {
      const stats = await firstValueFrom(
        this.http.get<GamePlayStats>(
          `/api/workspaces/${encodeURIComponent(workspaceId)}/games/${encodeURIComponent(gameId)}/stats`,
          { ...inlineErrors(), params: { days } }
        )
      );
      if (request === this.request) this.stats.set(stats);
    } catch {
      if (request === this.request) this.error.set('The statistics could not be loaded.');
    } finally {
      if (request === this.request) this.loading.set(false);
    }
  }
}
