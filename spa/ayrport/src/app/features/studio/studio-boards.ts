import { HttpClient, httpResource } from '@angular/common/http';
import { Component, computed, inject, input, signal } from '@angular/core';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { ConfirmDialogComponent, LoadErrorComponent } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { formatScore } from '@/features/works/score-format';

/** `GET /api/workspaces/{id}/works/{workId}/boards`: a board of the active version's file, with how many have a score on it. */
export interface StudioBoard {
  board: string;
  title: string;
  order: 'highest' | 'lowest';
  format: 'number' | 'time';
  decimals: number;
  players: number;
  testPlayers: number;
}

/** The scoreboards that a title's file has. They change with another version; here a board is emptied. */
@Component({
  selector: 'app-studio-boards',
  imports: [ConfirmDialogComponent, LoadErrorComponent],
  template: `
    @if (boards.hasValue()) {
      <section class="card" aria-labelledby="boards-title" data-testid="studio-boards">
        <h2 id="boards-title" class="section-title">Scoreboards</h2>
        <p class="mt-2 text-sm text-fg-2">
          They are in <code>boards</code> in the live version’s <code>ayr.json</code>. To add or
          change one, make another version. A board that keeps its <code>id</code> keeps its scores.
        </p>
        @if (boards.value().length) {
          <ul class="mt-5 divide-y divide-line">
            @for (board of boards.value(); track board.board) {
              <li class="flex flex-wrap items-center justify-between gap-3 py-3">
                <div class="min-w-0 wrap-anywhere">
                  <p class="font-medium" dir="auto">{{ board.title }}</p>
                  <p class="mt-0.5 text-xs text-fg-3">
                    <code>{{ board.board }}</code> ·
                    {{ board.order === 'lowest' ? 'Lower wins' : 'Higher wins' }} · Reads as
                    {{ sample(board) }} · {{ board.players }}
                    {{ board.players === 1 ? 'player' : 'players' }}
                    @if (board.testPlayers) {
                      · {{ board.testPlayers }} in tests
                    }
                  </p>
                </div>
                @if (canEdit() && board.players + board.testPlayers) {
                  <button
                    type="button"
                    class="btn btn-sm btn-ghost"
                    (click)="error.set(''); emptying.set(board)"
                  >
                    Empty<span class="sr-only"> {{ board.title }}</span>
                  </button>
                }
              </li>
            }
          </ul>
        } @else {
          <p class="mt-5 text-sm text-fg-3">The live version has none.</p>
        }
        @if (error()) {
          <p class="mt-3 text-sm text-danger-fg" role="alert">{{ error() }}</p>
        }
      </section>
      @if (emptying(); as board) {
        <app-confirm-dialog
          [title]="'Empty ' + board.title + '?'"
          [message]="
            'All ' +
            (board.players + board.testPlayers) +
            ' scores on it go, and nobody gets them back.'
          "
          confirmLabel="Empty the board"
          [busy]="busy()"
          (confirmed)="empty(board)"
          (cancelled)="emptying.set(null)"
        />
      }
    } @else if (boards.error()) {
      <app-load-error message="The scoreboards could not be loaded." (retry)="boards.reload()" />
    }
  `,
})
export class StudioBoardsComponent {
  private readonly http = inject(HttpClient);
  readonly base = input.required<string>();
  /** The live version. Another one can have other boards. */
  readonly release = input<string | null>(null);
  readonly canEdit = input(true);

  private readonly url = computed(() => `${this.base()}/boards`);
  protected readonly boards = httpResource<StudioBoard[]>(() => {
    this.release();
    return { url: this.url(), ...inlineErrors() };
  });
  protected readonly emptying = signal<StudioBoard | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected sample({ format, decimals }: StudioBoard): string {
    return formatScore(83_456, format === 'time' ? { format } : { format, decimals });
  }

  protected async empty({ board }: StudioBoard): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await firstValueFrom(
        this.http.delete(`${this.url()}/${encodeURIComponent(board)}/scores`, inlineErrors())
      );
      this.boards.reload();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
      this.emptying.set(null);
    }
  }
}
