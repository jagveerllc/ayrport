import { Component, computed, input, output } from '@angular/core';
import { type Params, RouterLink } from '@angular/router';
import { priceLine } from '@/shared/titles/buy';
import { TitleName } from '@/shared/titles/title-name';
import { formatDuration } from '@/shared/utils/duration';
import { workPath } from '../works/work-view';
import type { ExploreCard } from './explore-card';

/** What a card is, and the way to the whole title. */
@Component({
  selector: 'app-feed-caption',
  imports: [RouterLink, TitleName],
  styleUrl: './feed-caption.css',
  template: `
    <div class="caption" aria-live="polite" aria-atomic="true">
      <div class="flex min-w-0 items-center gap-2">
        @if (won(); as last) {
          <span class="truncate text-sm text-fg-2" role="status" i18n
            >Won in {{ time(last.best!) }}</span
          >
          <button
            type="button"
            class="-my-2 shrink-0 cursor-pointer py-2 text-sm font-semibold underline"
            (click)="challenge.emit(last)"
            data-testid="challenge-friend"
            i18n
          >
            Challenge a friend
          </button>
        } @else {
          @if (byline(); as text) {
            <span class="source" [title]="text">{{ text }}</span>
          } @else {
            <a
              [routerLink]="page()"
              class="source"
              [title]="card().workTitle"
              [attr.lang]="card().language"
              >{{ card().workTitle }}</a
            >
          }
          @if (hint()) {
            <span class="shrink-0 text-sm text-fg-2" role="status">{{ hint() }}</span>
          }
        }
      </div>
      <h2
        class="heavy"
        dir="auto"
        [attr.lang]="card().language"
        [title]="card().title"
        [appTitleName]="card().title"
      >
        {{ card().title }}
      </h2>
      @if (card().remixCredit; as credit) {
        <p class="mt-1 truncate text-sm text-fg-2" [title]="credit" i18n>
          Original creator · <bdi>{{ credit }}</bdi>
        </p>
      }
      @if (card().objective; as text) {
        <p class="said" [title]="text" dir="auto" [attr.lang]="card().language">{{ text }}</p>
      }
    </div>
    <div class="text-center">
      @if (!card().requiresAcknowledgement) {
        <a
          class="btn btn-primary full"
          [routerLink]="whole().path"
          [queryParams]="whole().params"
          data-testid="full-title"
        >
          @if (whole().params) {
            <ng-container i18n>Continue</ng-container>
          } @else {
            <ng-container i18n>Full title</ng-container>
          }
        </a>
        @if (card().purchase; as purchase) {
          <p class="mt-1 text-sm font-semibold">{{ priceLine(purchase) }}</p>
        }
      }
      @if (card().completed) {
        <span class="mt-1 block text-sm font-semibold text-success-fg" role="status" i18n
          >Completed</span
        >
      }
    </div>
  `,
})
export class FeedCaption {
  readonly card = input.required<ExploreCard>();
  readonly hint = input('');
  /** If the preview fails, offer the artifact page. */
  readonly failed = input(false);
  /** The card before this one, when it was just won. */
  readonly won = input<ExploreCard | null>(null);
  readonly challenge = output<ExploreCard>();
  protected readonly priceLine = priceLine;
  protected readonly time = (seconds: number) => formatDuration(seconds, 'second', 'narrow');

  protected readonly byline = computed(() => {
    const { requiresAcknowledgement, creators } = this.card();
    return requiresAcknowledgement && creators?.map(({ name }) => name).join(', ');
  });
  protected readonly page = computed(() => {
    const { workId, workSlug, maker } = this.card();
    return workPath({ id: workId, slug: workSlug, maker });
  });
  protected readonly whole = computed<{ path: string; params?: Params }>(() => {
    const { purchase, continueAt } = this.card();
    if (purchase || this.failed()) return { path: this.page() };
    return {
      path: this.page() + '/open',
      params: continueAt ? { chapter: continueAt } : undefined,
    };
  });
}
