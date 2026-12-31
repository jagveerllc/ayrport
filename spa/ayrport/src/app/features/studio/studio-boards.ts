import { HttpClient } from '@angular/common/http';
import {
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { formatScore } from '@/features/works/score-format';

type BoardOrder = 'descending' | 'ascending';
type BoardFormat = 'integer' | 'time' | 'decimal';
const MAX_BOARD_DECIMALS = 4;

const orderLabel = (order: BoardOrder) => (order === 'ascending' ? 'Lower wins' : 'Higher wins');

function formatLabel({ format, decimals }: { format: BoardFormat; decimals: number }): string {
  if (format === 'time') return 'Time';
  if (format === 'integer') return 'Points';
  return `Decimal (${decimals} ${decimals === 1 ? 'place' : 'places'})`;
}

/** `GET /api/workspaces/{id}/works/{workId}/boards`: a board's settings and players, for the work's editors. */
export interface StudioBoard {
  board: string;
  title: string | null;
  order: BoardOrder;
  format: BoardFormat;
  decimals: number;
  players: number;
  previewPlayers: number;
  createdAt: string;
}

/** The board being made or edited. */
interface BoardForm {
  isNew: boolean;
  board: string;
  title: string;
  order: BoardOrder;
  format: BoardFormat;
  decimals: number;
  /** The order as saved: changing it keeps the scores players have. */
  savedOrder: BoardOrder;
}

/** Boards per work, made here or by the first score on them in a preview. */
export const MAX_BOARDS = 32;
export const MAX_BOARD_TITLE = 40;
const BOARD_KEY = /^[A-Za-z0-9_-]{1,32}$/;

/** A board's key made readable ("best_time" reads "Best time"), as the work page names a board without a title. */
export function readableKey(board: string): string {
  const words = board.replace(/[_-]+/g, ' ').trim();
  return words ? words[0].toUpperCase() + words.slice(1) : board;
}

/** An example score for the format's preview: 83,456 points, 1:23.456 or 834.56. */
function sample(format: BoardFormat, decimals: number): string {
  if (format === 'time') return formatScore(83_456, { format });
  return formatScore(83_456, { format: 'number', decimals: format === 'decimal' ? decimals : 0 });
}

/**
 * The work's scoreboards in the studio: each board's title, order (higher or lower wins) and format (points, a time
 * in milliseconds, or a decimal), with its players. Editors set a board up before the work first scores on it, change
 * how it reads, or delete it with its scores. Hidden when the caller can't see them.
 */
@Component({
  selector: 'app-studio-boards',
  imports: [LoadErrorComponent, FormsModule, ConfirmDialogComponent],
  template: `
    @if (boards(); as list) {
      <section class="card" aria-labelledby="boards-title" data-testid="studio-boards">
        <div class="flex flex-wrap items-center justify-between gap-3">
          <h2 id="boards-title" class="section-title">Scoreboards</h2>
          <span class="text-xs text-fg-3">{{ list.length }} of {{ maxBoards }} boards</span>
        </div>
        <p class="mt-2 text-sm text-fg-2">
          Make a board for each key that your game scores on (<code>scores.submit</code>), or play
          the game in a preview: a first score there makes its board. Players can't add boards.
          Title and scoring changes apply as soon as you save.
        </p>

        @if (list.length > 0) {
          <ul class="mt-5 divide-y divide-line">
            @for (board of list; track board.board) {
              <li class="flex flex-wrap items-center justify-between gap-3 py-3">
                <div class="min-w-0">
                  <p class="font-medium text-fg">{{ board.title ?? readable(board.board) }}</p>
                  <p class="mt-0.5 text-xs text-fg-3">
                    <code>{{ board.board }}</code> · {{ order(board.order) }} ·
                    {{ format(board) }} · {{ board.players }}
                    {{ board.players === 1 ? 'player' : 'players' }}
                    @if (board.previewPlayers > 0) {
                      · {{ board.previewPlayers }} in preview
                    }
                  </p>
                </div>
                @if (canEdit()) {
                  <div class="flex gap-2">
                    <button type="button" class="btn btn-sm btn-secondary" (click)="edit(board)">
                      Edit<span class="sr-only"> {{ board.board }}</span>
                    </button>
                    <button
                      type="button"
                      class="btn btn-sm btn-ghost"
                      (click)="confirmDelete.set(board)"
                    >
                      Delete<span class="sr-only"> {{ board.board }}</span>
                    </button>
                  </div>
                }
              </li>
            }
          </ul>
        } @else {
          <p class="mt-5 text-sm text-fg-3">No boards yet.</p>
        }

        @if (editing(); as form) {
          <form class="mt-5 box p-4" (ngSubmit)="save()" data-testid="board-form">
            <h3 class="card-title">{{ form.isNew ? 'New board' : 'Edit ' + form.board }}</h3>
            @if (form.isNew) {
              <label for="board-key" class="mt-4 block text-sm font-medium text-fg">Key</label>
              <input
                id="board-key"
                name="board"
                class="mt-2 input font-mono"
                required
                maxlength="32"
                pattern="[A-Za-z0-9_-]+"
                autocomplete="off"
                [ngModel]="form.board"
                (ngModelChange)="patch({ board: $event })"
              />
              <p class="mt-1 text-xs text-fg-3">The name the game submits to, such as best_time.</p>
              @if (taken()) {
                <p class="mt-1 text-sm text-danger-fg" role="alert">
                  A board has this key already. Edit that board, or choose another key.
                </p>
              }
            }
            <label for="board-title" class="mt-4 block text-sm font-medium text-fg">Title</label>
            <input
              id="board-title"
              name="title"
              class="mt-2 input"
              [maxlength]="maxTitle"
              [placeholder]="readable(form.board)"
              [ngModel]="form.title"
              (ngModelChange)="patch({ title: $event })"
            />
            <div class="mt-4 grid gap-4 sm:grid-cols-2">
              <div>
                <label for="board-order" class="block text-sm font-medium text-fg">Ranking</label>
                <select
                  id="board-order"
                  name="order"
                  class="mt-2 select"
                  [ngModel]="form.order"
                  (ngModelChange)="patch({ order: $event })"
                >
                  <option value="descending">Higher wins (points)</option>
                  <option value="ascending">Lower wins (times, moves)</option>
                </select>
              </div>
              <div>
                <label for="board-format" class="block text-sm font-medium text-fg"
                  >Scores read as</label
                >
                <select
                  id="board-format"
                  name="format"
                  class="mt-2 select"
                  [ngModel]="form.format"
                  (ngModelChange)="
                    patch({ format: $event, decimals: $event === 'decimal' ? 2 : 0 })
                  "
                >
                  <option value="integer">Points</option>
                  <option value="time">Time (milliseconds)</option>
                  <option value="decimal">Decimal</option>
                </select>
              </div>
            </div>
            @if (form.format === 'decimal') {
              <label for="board-decimals" class="mt-4 block text-sm font-medium text-fg"
                >Decimal places</label
              >
              <select
                id="board-decimals"
                name="decimals"
                class="mt-2 select"
                [ngModel]="form.decimals"
                (ngModelChange)="patch({ decimals: +$event })"
              >
                @for (places of decimalOptions; track places) {
                  <option [ngValue]="places">{{ places }}</option>
                }
              </select>
            }
            <p class="mt-3 text-xs text-fg-3" data-testid="board-sample">
              A score of 83456 reads <strong class="text-fg-2">{{ preview() }}</strong>.
            </p>
            @if (!form.isNew && form.order !== form.savedOrder) {
              <p class="mt-2 text-xs text-warning-fg">
                Players keep the best they have now; delete the board to start it over.
              </p>
            }
            @if (formError()) {
              <p class="mt-3 text-sm text-danger-fg" role="alert">{{ formError() }}</p>
            }
            <div class="mt-4 flex gap-2">
              <button type="submit" class="btn btn-primary" [disabled]="saving() || !valid()">
                {{ saving() ? 'Saving…' : 'Save board' }}
              </button>
              <button type="button" class="btn btn-ghost" (click)="editing.set(null)">
                Cancel
              </button>
            </div>
          </form>
        } @else if (canEdit()) {
          <button
            type="button"
            class="btn btn-secondary mt-5"
            [disabled]="list.length >= maxBoards"
            (click)="startNew()"
          >
            Add board
          </button>
        }
        @if (error()) {
          <p class="mt-3 text-sm text-danger-fg" role="alert">{{ error() }}</p>
        }
      </section>

      @if (confirmDelete(); as board) {
        <app-confirm-dialog
          [title]="'Delete ' + (board.title ?? readable(board.board)) + '?'"
          [message]="
            'Its ' +
            (board.players + board.previewPlayers) +
            ' scores are deleted. Players can no longer score on ' +
            board.board +
            '.'
          "
          confirmLabel="Delete board"
          [busy]="deleting()"
          (confirmed)="remove(board)"
          (cancelled)="confirmDelete.set(null)"
        />
      }
    } @else if (failed()) {
      <app-load-error message="The scoreboards could not be loaded." (retry)="load()" />
    }
  `,
})
export class StudioBoardsComponent {
  private readonly http = inject(HttpClient);
  readonly workspaceId = input.required<string>();
  readonly workId = input.required<string>();
  /** Whether the caller may change them (an editor of a workspace that may publish). */
  readonly canEdit = input(true);
  readonly saved = output<void>();

  protected readonly maxBoards = MAX_BOARDS;
  protected readonly maxTitle = MAX_BOARD_TITLE;
  protected readonly decimalOptions = Array.from({ length: MAX_BOARD_DECIMALS }, (_, i) => i + 1);
  protected readonly boards = signal<StudioBoard[] | null>(null);
  protected readonly editing = signal<BoardForm | null>(null);
  protected readonly confirmDelete = signal<StudioBoard | null>(null);
  protected readonly saving = signal(false);
  protected readonly deleting = signal(false);
  protected readonly failed = signal(false);
  protected readonly error = signal('');
  protected readonly formError = signal('');
  protected readonly preview = computed(() => {
    const form = this.editing();
    return form ? sample(form.format, form.decimals) : '';
  });
  /** The key of a new board that another one has. */
  protected readonly taken = computed(() => {
    const form = this.editing();
    return !!form?.isNew && !!this.boards()?.some((board) => board.board === form.board);
  });
  protected readonly valid = computed(() => {
    const form = this.editing();
    return (
      !!form &&
      !this.taken() &&
      BOARD_KEY.test(form.board) &&
      form.title.trim().length <= MAX_BOARD_TITLE &&
      !/[\r\n]/.test(form.title)
    );
  });

  constructor() {
    effect(() => {
      const url = this.url();
      untracked(() => void this.load(url));
    });
  }

  private url(): string {
    return `/api/workspaces/${encodeURIComponent(this.workspaceId())}/works/${encodeURIComponent(this.workId())}/boards`;
  }

  protected async load(url = this.url()): Promise<void> {
    try {
      this.boards.set(await firstValueFrom(this.http.get<StudioBoard[]>(url, inlineErrors())));
      this.failed.set(false);
    } catch {
      this.boards.set(null);
      this.failed.set(true);
    }
  }

  protected readable(board: string): string {
    return readableKey(board);
  }

  protected order(order: BoardOrder): string {
    return orderLabel(order);
  }

  protected format(board: StudioBoard): string {
    return formatLabel(board);
  }

  hasEdits(): boolean {
    const form = this.editing();
    if (!form) return false;
    const saved = form.isNew ? null : this.boards()?.find((board) => board.board === form.board);
    return (
      form.board !== (saved?.board ?? '') ||
      form.title !== (saved?.title ?? '') ||
      form.order !== (saved?.order ?? 'descending') ||
      form.format !== (saved?.format ?? 'integer') ||
      form.decimals !== (saved?.decimals ?? 0)
    );
  }

  protected startNew(): void {
    this.formError.set('');
    this.editing.set({
      isNew: true,
      board: '',
      title: '',
      order: 'descending',
      format: 'integer',
      decimals: 0,
      savedOrder: 'descending',
    });
  }

  protected edit(board: StudioBoard): void {
    this.formError.set('');
    this.editing.set({
      isNew: false,
      board: board.board,
      title: board.title ?? '',
      order: board.order,
      format: board.format,
      decimals: board.decimals,
      savedOrder: board.order,
    });
  }

  protected patch(change: Partial<BoardForm>): void {
    const form = this.editing();
    if (form) this.editing.set({ ...form, ...change });
  }

  protected async save(): Promise<void> {
    const form = this.editing();
    if (!form || !this.valid() || this.saving()) return;
    this.saving.set(true);
    this.formError.set('');
    try {
      const saved = await firstValueFrom(
        this.http.put<StudioBoard>(
          `${this.url()}/${encodeURIComponent(form.board)}`,
          {
            title: form.title.trim() || null,
            order: form.order,
            format: form.format,
            decimals: form.format === 'decimal' ? form.decimals : 0,
          },
          inlineErrors()
        )
      );
      const list = this.boards() ?? [];
      this.boards.set(
        [...list.filter((b) => b.board !== saved.board), saved].sort((a, b) =>
          a.board < b.board ? -1 : a.board > b.board ? 1 : 0
        )
      );
      this.editing.set(null);
      this.saved.emit();
    } catch (error) {
      this.formError.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }

  protected async remove(board: StudioBoard): Promise<void> {
    if (this.deleting()) return;
    this.deleting.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        this.http.delete(`${this.url()}/${encodeURIComponent(board.board)}`, inlineErrors())
      );
      this.saved.emit();
      this.boards.set((this.boards() ?? []).filter((b) => b.board !== board.board));
      if (this.editing()?.board === board.board) this.editing.set(null);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.deleting.set(false);
      this.confirmDelete.set(null);
    }
  }
}
