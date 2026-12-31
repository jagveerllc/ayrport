import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { formatDate, formatNumber } from '@jagveerllc/platform/i18n';
import { onReturn } from '@/core/page-history';
import { formatDuration } from '@/shared/utils/duration';

/** One of the work's achievements on its page; a hidden one only once the caller unlocked it. */
export interface WorkAchievement {
  id: string;
  title: string;
  description: string | null;
  hidden: boolean;
  /** The share of the work's recent players who have it, 0 to 1; null while it has none. */
  rate: number | null;
  /** When the caller unlocked it; null while locked (or signed out). */
  unlockedAt: string | null;
}

/** `GET /api/works/{workId}/achievements`. */
export interface WorkAchievements {
  total: number;
  /** The caller's unlocks; null when signed out. */
  unlocked: number | null;
  /** The work's signed-in players in the last `windowDays` days: what the rates count. */
  players: number;
  windowDays: number;
  /** Hidden achievements the caller hasn't unlocked, left out of the list. */
  hiddenLocked: number;
  achievements: WorkAchievement[];
}

/** With fewer recent players than this, a rate says more about chance than about the achievement. */
const PLAYERS_FOR_RATES = 10;

/**
 * The work's achievements on its page: what each asks, how many recent players have it, and which the signed-in
 * player unlocked. Nothing at all for a work without achievements, or when they can't be loaded.
 */
@Component({
  selector: 'app-work-achievements',
  template: `
    @let data = achievements();
    @if (data && data.total > 0) {
      <section aria-labelledby="achievements-title" data-testid="work-achievements">
        <div class="flex flex-wrap items-baseline justify-between gap-2">
          <h2 id="achievements-title" class="section-title" i18n>Achievements</h2>
          @if (data.unlocked !== null) {
            <p class="text-fg-3" data-testid="achievements-progress" i18n>
              You unlocked <strong class="text-fg">{{ data.unlocked }}</strong> of {{ data.total }}
            </p>
          }
        </div>
        <p class="mt-1 mb-4 text-fg-3">{{ ratesNote() }}</p>
        <ul class="rows">
          @for (achievement of data.achievements; track achievement.id) {
            <li>
              <div class="min-w-0 flex-1 wrap-anywhere">
                <h3 class="rows-name" [attr.lang]="language()">{{ achievement.title }}</h3>
                @if (achievement.description) {
                  <p [attr.lang]="language()">{{ achievement.description }}</p>
                }
                @let facts = factsOf(achievement);
                @if (facts) {
                  <p class="rows-text">{{ facts }}</p>
                }
              </div>
              @if (achievement.unlockedAt) {
                <span class="round" aria-hidden="true">✓</span>
              }
            </li>
          }
        </ul>
        @if (data.hiddenLocked > 0) {
          <p class="mt-3 text-fg-3" i18n>
            Hidden achievements, shown once unlocked: {{ data.hiddenLocked }}
          </p>
        }
      </section>
    }
  `,
})
export class WorkAchievementsComponent {
  private readonly http = inject(HttpClient);
  readonly workId = input.required<string>();
  /** Of the titles and descriptions, which are from the file. */
  readonly language = input<string | null>();
  protected readonly achievements = signal<WorkAchievements | null>(null);
  protected readonly ratesNote = computed(() => {
    const data = this.achievements();
    if (!data || data.players < PLAYERS_FOR_RATES)
      return $localize`What the game asks of you, as its studio describes it.`;
    return $localize`Rates count the ${formatNumber(data.players)}:count: signed-in players who played in the last ${formatDuration(data.windowDays, 'day')}:days:.`;
  });

  constructor() {
    effect(() => {
      const id = this.workId();
      untracked(() => {
        this.achievements.set(null);
        void this.load(id);
      });
    });
    // The player may have unlocked something.
    onReturn(() => void this.load(this.workId()));
  }

  private async load(id: string): Promise<void> {
    try {
      this.achievements.set(
        await firstValueFrom(
          this.http.get<WorkAchievements>(
            `/api/works/${encodeURIComponent(id)}/achievements`,
            inlineErrors()
          )
        )
      );
    } catch {
      // A convenience on the page: without it the work is still there to play.
    }
  }

  /** The line under an achievement: how common it is, the player's own progress, and whether it was hidden. */
  protected factsOf(achievement: WorkAchievement): string {
    const data = this.achievements();
    const facts: string[] = [];
    if (achievement.rate !== null && data && data.players >= PLAYERS_FOR_RATES) {
      const rate = formatNumber(achievement.rate, { style: 'percent', maximumFractionDigits: 1 });
      facts.push($localize`${rate}:rate: of players`);
    }
    if (achievement.unlockedAt)
      facts.push($localize`Unlocked ${formatDate(achievement.unlockedAt)}:unlockedAt:`);
    else if (data?.unlocked != null) facts.push($localize`Locked`);
    if (achievement.hidden) facts.push($localize`Hidden`);
    return facts.join(' · ');
  }
}
