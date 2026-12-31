import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { Instance } from '@/core/instance';
import { Icon } from '@/shared/components/icon';
import { thumbnail } from '../works/work-media';
import { DailyStreak, type DailyChallenge } from './daily-streak';
import type { ExploreCard } from './explore-card';
import { formatDuration } from '@/shared/utils/duration';

/** The way from the start page to the day's challenge. Nothing while there is none, or when it can't be read. */
@Component({
  selector: 'app-daily-challenge',
  imports: [Icon, RouterLink],
  host: { class: 'block empty:hidden' },
  template: `
    @if (card(); as card) {
      <a routerLink="/explore" [queryParams]="{ daily: 1 }" data-testid="daily-challenge">
        @if (card.cover?.public && card.cover; as image) {
          <img [src]="thumbnail(image).url" alt="" />
        }
        <span class="words">
          <span class="when">{{ label() }}</span>
          <span class="name" [attr.lang]="card.language">{{ card.title }}</span>
          <span class="text" [attr.lang]="card.language"
            >{{ card.workTitle }}. {{ card.objective }}</span
          >
        </span>
        <span class="play"
          ><app-icon name="play" [size]="14" /><ng-container i18n>Play</ng-container></span
        >
      </a>
    }
  `,
  styles: `
    a {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 1rem 1.5rem;
      margin-top: 1.25rem;
      padding: 1rem 1.75rem 1rem 1rem;
      border-radius: 0.75rem;
      background: var(--color-surface);
    }
    a:hover {
      background: color-mix(in srgb, var(--color-fg) 6%, var(--color-surface));
    }
    img {
      width: 5.5rem;
      height: 5.5rem;
      border-radius: 0.5rem;
      object-fit: cover;
    }
    .words {
      flex: 1 1 13rem;
      min-width: 0;
      overflow-wrap: anywhere;
    }
    .words > span {
      display: block;
    }
    .when {
      color: var(--accent-fg);
      font-size: 0.9375rem;
      font-weight: 700;
    }
    .name {
      margin-top: 0.25rem;
      font-size: 2.125rem;
      font-weight: 900;
      letter-spacing: -0.016em;
      line-height: 1;
    }
    .text {
      margin-top: 0.375rem;
      color: var(--color-fg-2);
      font-weight: 500;
    }
    .play {
      display: inline-flex;
      align-items: center;
      gap: 0.5rem;
      min-height: 3rem;
      padding-inline: 1.5rem;
      border-radius: 999px;
      background: var(--accent);
      color: var(--on-accent);
      font-weight: 700;
    }
    @media (max-width: 39.99rem) {
      a {
        padding: 0.875rem;
        gap: 0.875rem;
      }
      img {
        width: 4.5rem;
        height: 4.5rem;
      }
      .words {
        flex-basis: 10rem;
      }
      .name {
        font-size: 1.5rem;
      }
      .text {
        font-size: 0.9375rem;
      }
      .play {
        display: none;
      }
    }
    @media (forced-colors: active) {
      a,
      .play {
        border: 1px solid;
      }
    }
  `,
})
export class DailyChallengePanel {
  private readonly streak = inject(DailyStreak);
  private readonly today = signal<DailyChallenge<ExploreCard> | null>(null);
  private readonly lists = inject(Instance).lists;
  /** It is known whether there is one. */
  readonly settled = signal(!this.lists);
  protected readonly thumbnail = thumbnail;
  protected readonly card = computed(() => this.today()?.challenge ?? null);
  protected readonly label = computed(() => {
    const day = this.today()!.day;
    const days = this.streak.days(day);
    return [
      $localize`Today’s challenge`,
      this.streak.won(day) && $localize`Won`,
      days > 1 && $localize`${formatDuration(days, 'day')}:days: in a row`,
    ]
      .filter(Boolean)
      .join(', ');
  });

  constructor() {
    if (!this.lists) return;
    inject(HttpClient)
      .get<DailyChallenge<ExploreCard>>('/api/explore/daily', inlineErrors())
      .pipe(
        takeUntilDestroyed(),
        finalize(() => this.settled.set(true))
      )
      .subscribe({ next: (today) => this.today.set(today), error: () => undefined });
  }
}
