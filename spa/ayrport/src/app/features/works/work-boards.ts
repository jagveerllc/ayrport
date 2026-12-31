import { HttpClient } from '@angular/common/http';
import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { onReturn } from '@/core/page-history';
import { type BoardDisplay, type BoardOrder, formatScore } from './score-format';
import { inlineErrors } from '@jagveerllc/platform/http';
import { formatNumber } from '@jagveerllc/platform/i18n';
import { ProfileName, type ProfileSummary } from '@jagveerllc/platform/profiles';

/** One of a board's top ten: the player (null: anonymous) and whether it is the caller's own. */
export interface WorkBoardEntry {
  rank: number;
  player: ProfileSummary | null;
  score: number;
  mine: boolean;
}

/** `GET /api/works/{workId}/scores`: one of the work's scoreboards, and the caller's own best on it. */
export interface WorkBoard extends BoardDisplay {
  board: string;
  /** What the maker calls it. */
  title: string;
  order: BoardOrder;
  players: number;
  /** The best score by the board's order: the lowest where lower wins. */
  topScore: number;
  myScore: number | null;
  myRank: number | null;
  /** The top ten, best first; equal scores share a rank. */
  top: WorkBoardEntry[];
}

/**
 * The work's scoreboards on its page: each board's best score and players, and the signed-in player's own best and
 * rank. Nothing at all for a work without scores, or when they can't be loaded.
 */
@Component({
  selector: 'app-work-boards',
  imports: [ProfileName],
  template: `
    @if (boards().length > 0) {
      <section aria-labelledby="boards-title" data-testid="work-boards">
        <h2 id="boards-title" class="section-title" i18n>Scoreboards</h2>
        <p class="mt-1 mb-4 text-fg-3" i18n>
          Best scores the game reported. Players are anonymous until they show their name.
        </p>
        <ul class="board-list">
          @for (board of boards(); track board.board) {
            <li>
              <h3 class="rows-name" [attr.lang]="language()">{{ board.title }}</h3>
              <p class="heavy mt-3 text-4xl tabular-nums">
                {{ score(board, board.topScore) }}
              </p>
              <p class="mt-1 text-fg-3">{{ bestOf(board.players) }}</p>
              @if (board.top.length > 0) {
                <ol class="mt-4 space-y-1" aria-label="Best scores" i18n-aria-label>
                  @for (entry of board.top; track $index) {
                    <li
                      class="flex items-center gap-2"
                      [class.font-semibold]="entry.mine"
                      [class.text-fg]="entry.mine"
                      [class.text-fg-2]="!entry.mine"
                    >
                      <span class="w-7 shrink-0 tabular-nums text-fg-3">{{ entry.rank }}.</span>
                      <span class="min-w-0 flex-1">
                        @if (entry.player; as player) {
                          <app-profile-name [profile]="player" />
                        } @else {
                          <i>{{ anonymous }}</i>
                        }
                        @if (entry.mine) {
                          &ngsp;<span class="sr-only" i18n>(you)</span>
                        }
                      </span>
                      <span class="tabular-nums">{{ score(board, entry.score) }}</span>
                    </li>
                  }
                </ol>
              }
              @if (board.myScore !== null) {
                <p class="mt-3 text-fg-2">
                  <ng-container i18n
                    >Your best
                    <strong class="text-fg tabular-nums">{{
                      score(board, board.myScore)
                    }}</strong></ng-container
                  >
                  @if (board.myRank !== null) {
                    <ng-container i18n>(place {{ format(board.myRank) }})</ng-container>
                  }
                </p>
              }
            </li>
          }
        </ul>
      </section>
    }
  `,
})
export class WorkBoardsComponent {
  private readonly http = inject(HttpClient);
  readonly workId = input.required<string>();
  /** Of the titles, which are from the file. */
  readonly language = input<string | null>();
  protected readonly boards = signal<WorkBoard[]>([]);
  protected readonly anonymous = $localize`Anonymous`;

  constructor() {
    effect(() => {
      const id = this.workId();
      untracked(() => {
        this.boards.set([]);
        void this.load(id);
      });
    });
    // The person may have a new score.
    onReturn(() => this.reload());
  }

  reload(): void {
    void this.load(this.workId());
  }

  private async load(id: string): Promise<void> {
    try {
      this.boards.set(
        await firstValueFrom(
          this.http.get<WorkBoard[]>(`/api/works/${encodeURIComponent(id)}/scores`, inlineErrors())
        )
      );
    } catch {
      // A convenience on the page: without it the work is still there to play.
    }
  }

  protected bestOf(players: number): string {
    return players === 1
      ? $localize`Best of 1 player`
      : $localize`Best of ${formatNumber(players)}:count: players`;
  }

  protected score(board: WorkBoard, score: number): string {
    return formatScore(score, board);
  }

  protected format(n: number): string {
    return formatNumber(n);
  }
}
