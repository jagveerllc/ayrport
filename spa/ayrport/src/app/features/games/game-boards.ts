import { HttpClient } from '@angular/common/http';
import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { onReturn } from '@/core/page-history';
import { BoardFormat, BoardOrder, formatScore } from './score-format';
import { inlineErrors } from '@jagveerllc/platform/http';
import { formatNumber } from '@jagveerllc/platform/i18n';
import { ProfileName, type ProfileSummary } from '@jagveerllc/platform/profiles';

/** One of a board's top ten: the player (null: anonymous) and whether it is the caller's own. */
export interface GameBoardEntry {
  rank: number;
  player: ProfileSummary | null;
  score: number;
  mine: boolean;
}

/** `GET /api/games/{gameId}/scores`: one of the game's scoreboards, and the caller's own best on it. */
export interface GameBoard {
  board: string;
  /** The studio's title, or the board's key made readable ("best_time" reads "Best time"). */
  title: string;
  order: BoardOrder;
  format: BoardFormat;
  decimals: number;
  players: number;
  /** The best score by the board's order: the lowest on an ascending board. */
  topScore: number;
  myScore: number | null;
  myRank: number | null;
  /** The top ten, best first; equal scores share a rank. */
  top: GameBoardEntry[];
}

/**
 * The game's scoreboards on its page: each board's best score and players, and the signed-in player's own best and
 * rank. Nothing at all for a game without scores, or when they can't be loaded.
 */
@Component({
  selector: 'app-game-boards',
  imports: [ProfileName],
  template: `
    @if (boards().length > 0) {
      <section aria-labelledby="boards-title" data-testid="game-boards">
        <h2 id="boards-title" class="section-title" i18n>Scoreboards</h2>
        <p class="mt-1 mb-4 text-fg-3" i18n>
          Best scores the game reported. Players are anonymous until they show their name.
        </p>
        <ul class="board-list">
          @for (board of boards(); track board.board) {
            <li>
              <h3 class="rows-name">{{ board.title }}</h3>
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
export class GameBoardsComponent {
  private readonly http = inject(HttpClient);
  readonly gameId = input.required<string>();
  protected readonly boards = signal<GameBoard[]>([]);
  protected readonly anonymous = $localize`Anonymous`;

  constructor() {
    effect(() => {
      const id = this.gameId();
      untracked(() => {
        this.boards.set([]);
        void this.load(id);
      });
    });
    // The person may have a new score.
    onReturn(() => void this.load(this.gameId()));
  }

  private async load(id: string): Promise<void> {
    try {
      this.boards.set(
        await firstValueFrom(
          this.http.get<GameBoard[]>(`/api/games/${encodeURIComponent(id)}/scores`, inlineErrors())
        )
      );
    } catch {
      // A convenience on the page: without it the game is still there to play.
    }
  }

  protected bestOf(players: number): string {
    return players === 1
      ? $localize`Best of 1 player`
      : $localize`Best of ${formatNumber(players)}:count: players`;
  }

  protected score(board: GameBoard, score: number): string {
    return formatScore(score, board);
  }

  protected format(n: number): string {
    return formatNumber(n);
  }
}
