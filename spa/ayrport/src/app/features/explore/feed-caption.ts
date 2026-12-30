import { Component, computed, input, output } from '@angular/core';
import { type Params, RouterLink } from '@angular/router';
import { kindName } from '@/core/kinds';
import { priceLine } from '@/shared/titles/buy';
import { TitleName } from '@/shared/titles/title-name';
import { formatDuration } from '@/shared/utils/duration';
import { workPath } from '../works/works';
import { type ExploreCard, isWork } from './explore-card';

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
            <a [routerLink]="page()" class="source" [title]="card().gameTitle">{{
              card().gameTitle
            }}</a>
          }
          @if (hint()) {
            <span class="shrink-0 text-sm text-fg-2" role="status">{{ hint() }}</span>
          }
        }
      </div>
      <h2 class="heavy" dir="auto" [title]="card().title" [appTitleName]="card().title">
        {{ card().title }}
      </h2>
      @if (card().remixCredit; as credit) {
        <p class="mt-1 truncate text-sm text-fg-2" [title]="credit" i18n>
          Original creator · <bdi>{{ credit }}</bdi>
        </p>
      }
      @if (card().objective; as text) {
        <p class="said" [title]="text" dir="auto">{{ text }}</p>
      }
    </div>
    <div class="text-center">
      @if (!card().requiresAcknowledgement) {
        <a
          class="btn btn-primary full"
          [routerLink]="whole().path"
          [queryParams]="whole().params"
          (click)="opened.emit()"
          data-testid="full-title"
        >
          @switch (card().kind) {
            @case ('game') {
              @if (card().mode === 'continue' && !card().purchase) {
                <ng-container i18n>Continue</ng-container>
              } @else if (card().mode) {
                <ng-container i18n>Full title</ng-container>
              } @else {
                <ng-container i18n>Full game</ng-container>
              }
            }
            @case ('story') {
              <ng-container i18n>Full story</ng-container>
            }
            @case ('poem') {
              <ng-container i18n>Full poem</ng-container>
            }
            @case ('image') {
              <ng-container i18n>Full size</ng-container>
            }
            @case ('track') {
              <ng-container i18n>Full track</ng-container>
            }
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
  /** The scene couldn't be played, so the way on is the story's page. */
  readonly failed = input(false);
  /** The card before this one, when it was just won. */
  readonly won = input<ExploreCard | null>(null);
  readonly challenge = output<ExploreCard>();
  readonly opened = output<void>();
  protected readonly priceLine = priceLine;
  protected readonly time = (seconds: number) => formatDuration(seconds, 'second', 'narrow');

  /**
   * What a poem, graphic or track is, and by whom. The others name the title that they are from, unless there is nothing else to say.
   */
  protected readonly byline = computed(() => {
    const card = this.card();
    return (
      (isWork(card) || card.requiresAcknowledgement) &&
      [kindName(card.kind), card.author].filter(Boolean).join(', ')
    );
  });
  /** The page about the title. */
  protected readonly page = computed(() =>
    this.card().mode
      ? '/artifacts/' + this.card().gameId
      : workPath({ kind: this.card().kind, id: this.card().gameId })
  );
  /** Where all of it is played or read at once. A poem, graphic or track is on its page. */
  protected readonly whole = computed<{ path: string; params?: Params }>(() => {
    const { kind, gameletId: excerpt, revisionId: revision } = this.card();
    if (kind === 'game') {
      const path = this.card().purchase || this.failed() ? this.page() : this.page() + '/open';
      return {
        path,
        params: this.card().mode === 'continue' ? { slot: excerpt, revision } : undefined,
      };
    }
    if (this.card().purchase) return { path: this.page() };
    return kind === 'story' && !this.failed()
      ? { path: this.page() + '/read', params: { excerpt, revision } }
      : { path: this.page() };
  });
}
