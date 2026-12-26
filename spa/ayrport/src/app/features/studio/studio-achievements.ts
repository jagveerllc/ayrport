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

/** One of the game's achievements in the studio, with how many players unlocked it. */
export interface StudioAchievement {
  id: string;
  name: string;
  description: string | null;
  hidden: boolean;
  players: number;
  previewPlayers: number;
}

/** `GET /api/workspaces/{id}/games/{gameId}/achievements`. */
export interface StudioAchievements {
  /** The achievements as edited here, in order: what the studio's preview plays with. */
  achievements: StudioAchievement[];
}

/** A row being edited; `key` tracks it while its id changes. */
export interface AchievementRow {
  key: number;
  id: string;
  name: string;
  description: string;
  hidden: boolean;
  players: number;
}

export const MAX_ACHIEVEMENTS = 100;
export const MAX_ACHIEVEMENT_NAME = 60;
export const MAX_ACHIEVEMENT_DESCRIPTION = 200;
const ACHIEVEMENT_ID = /^[A-Za-z0-9_-]{1,32}$/;

/** Why a row can't be saved, or '' when it can. */
export function rowProblem(row: AchievementRow, rows: AchievementRow[]): string {
  if (!ACHIEVEMENT_ID.test(row.id)) return 'Use 1 to 32 letters, digits, - and _ for the id.';
  if (rows.some((other) => other !== row && other.id === row.id))
    return 'Another achievement has this id.';
  const name = row.name.trim();
  if (!name || [...name].length > MAX_ACHIEVEMENT_NAME || /[\r\n]/.test(name))
    return `Give it a name of one line, up to ${MAX_ACHIEVEMENT_NAME} characters.`;
  if (
    [...row.description.trim()].length > MAX_ACHIEVEMENT_DESCRIPTION ||
    /[\r\n]/.test(row.description)
  )
    return `Keep the description to one line of up to ${MAX_ACHIEVEMENT_DESCRIPTION} characters.`;
  return '';
}

/**
 * The game's achievements in the studio: what each asks (id, name, description), whether it stays hidden on the game
 * page until a player unlocks it, and how many players have it. Games unlock them with `achievements.unlock(id)`.
 */
@Component({
  selector: 'app-studio-achievements',
  imports: [LoadErrorComponent, FormsModule],
  template: `
    @if (data(); as current) {
      <section class="card" aria-labelledby="achievements-title" data-testid="studio-achievements">
        <div class="flex flex-wrap items-center justify-between gap-3">
          <h2 id="achievements-title" class="section-title">Achievements</h2>
          <span class="text-xs text-fg-3"
            >{{ editing() ? rows().length : current.achievements.length }} of
            {{ max }} achievements</span
          >
        </div>
        <p class="mt-2 text-sm text-fg-2">
          The game unlocks one with <code>achievements.unlock(id)</code>. Players see their names,
          descriptions and unlock rates on the game page; a hidden one stays off it until they
          unlock it. Changes take effect when you save.
        </p>

        @if (!editing()) {
          @if (current.achievements.length > 0) {
            <ul class="mt-5 divide-y divide-line">
              @for (achievement of current.achievements; track achievement.id) {
                <li class="py-3">
                  <p class="font-medium break-words text-fg">{{ achievement.name }}</p>
                  @if (achievement.description) {
                    <p class="mt-0.5 text-sm break-words text-fg-2">
                      {{ achievement.description }}
                    </p>
                  }
                  <p class="mt-0.5 text-xs text-fg-3">
                    <code>{{ achievement.id }}</code>
                    @if (achievement.hidden) {
                      · hidden
                    }
                    · {{ achievement.players }}
                    {{ achievement.players === 1 ? 'player' : 'players' }}
                    @if (achievement.previewPlayers > 0) {
                      · {{ achievement.previewPlayers }} in preview
                    }
                  </p>
                </li>
              }
            </ul>
          } @else {
            <p class="mt-5 text-sm text-fg-3">No achievements yet.</p>
          }
          @if (canEdit()) {
            <button type="button" class="btn btn-secondary mt-5" (click)="startEditing()">
              {{ current.achievements.length > 0 ? 'Edit achievements' : 'Add achievements' }}
            </button>
          }
        } @else {
          <form class="mt-5" (ngSubmit)="save()" data-testid="achievements-form">
            <ol class="space-y-4">
              @for (row of rows(); track row.key; let i = $index; let last = $last) {
                <li class="box p-4" [attr.aria-label]="'Achievement ' + (i + 1)">
                  <div class="grid gap-3 sm:grid-cols-[12rem_minmax(0,1fr)]">
                    <div>
                      <label
                        [for]="'achievement-id-' + row.key"
                        class="block text-sm font-medium text-fg"
                        >Id</label
                      >
                      <input
                        [id]="'achievement-id-' + row.key"
                        [name]="'id-' + row.key"
                        class="mt-2 input font-mono"
                        required
                        maxlength="32"
                        autocomplete="off"
                        [ngModel]="row.id"
                        (ngModelChange)="patch(row, { id: $event })"
                      />
                    </div>
                    <div>
                      <label
                        [for]="'achievement-name-' + row.key"
                        class="block text-sm font-medium text-fg"
                        >Name</label
                      >
                      <input
                        [id]="'achievement-name-' + row.key"
                        [name]="'name-' + row.key"
                        class="mt-2 input"
                        required
                        [maxlength]="maxName"
                        [ngModel]="row.name"
                        (ngModelChange)="patch(row, { name: $event })"
                      />
                    </div>
                  </div>
                  <label
                    [for]="'achievement-description-' + row.key"
                    class="mt-3 block text-sm font-medium text-fg"
                    >Description <span class="font-normal text-fg-3">(optional)</span></label
                  >
                  <input
                    [id]="'achievement-description-' + row.key"
                    [name]="'description-' + row.key"
                    class="mt-2 input"
                    [maxlength]="maxDescription"
                    [ngModel]="row.description"
                    (ngModelChange)="patch(row, { description: $event })"
                  />
                  <div class="mt-3 flex flex-wrap items-center justify-between gap-3">
                    <label class="flex items-center gap-2 text-sm text-fg-2">
                      <input
                        type="checkbox"
                        [id]="'achievement-hidden-' + row.key"
                        [name]="'hidden-' + row.key"
                        [ngModel]="row.hidden"
                        (ngModelChange)="patch(row, { hidden: $event })"
                      />
                      Hidden until unlocked
                    </label>
                    <div class="flex gap-2">
                      <button
                        type="button"
                        class="btn btn-sm btn-ghost"
                        [disabled]="i === 0"
                        (click)="move(i, -1)"
                      >
                        Up<span class="sr-only"> {{ row.name || row.id }}</span>
                      </button>
                      <button
                        type="button"
                        class="btn btn-sm btn-ghost"
                        [disabled]="last"
                        (click)="move(i, 1)"
                      >
                        Down<span class="sr-only"> {{ row.name || row.id }}</span>
                      </button>
                      <button type="button" class="btn btn-sm btn-ghost" (click)="remove(row)">
                        Remove<span class="sr-only"> {{ row.name || row.id }}</span>
                      </button>
                    </div>
                  </div>
                  @if (row.players > 0 && row.id !== originalId(row)) {
                    <p class="mt-2 text-xs text-warning-fg">
                      {{ row.players }} {{ row.players === 1 ? 'player has' : 'players have' }} this
                      achievement by its old id, {{ originalId(row) }}; they won’t have it under the
                      new one.
                    </p>
                  }
                  @if (problemOf(row); as message) {
                    <p class="mt-2 text-xs text-danger-fg">{{ message }}</p>
                  }
                </li>
              }
            </ol>
            <button
              type="button"
              class="btn btn-secondary mt-4"
              [disabled]="rows().length >= max"
              (click)="add()"
            >
              Add achievement
            </button>
            @if (removedWithPlayers() > 0) {
              <p class="mt-3 text-xs text-warning-fg">
                Removed achievements leave the game page. Players keep their unlocks, which come
                back if you add the same id again.
              </p>
            }
            @if (formError()) {
              <p class="mt-3 text-sm text-danger-fg" role="alert">{{ formError() }}</p>
            }
            <div class="mt-4 flex gap-2">
              <button type="submit" class="btn btn-primary" [disabled]="saving() || !valid()">
                {{ saving() ? 'Saving…' : 'Save achievements' }}
              </button>
              <button type="button" class="btn btn-ghost" (click)="cancel()">Cancel</button>
            </div>
          </form>
        }
      </section>
    } @else if (failed()) {
      <app-load-error message="The achievements could not be loaded." (retry)="load()" />
    }
  `,
})
export class StudioAchievementsComponent {
  private readonly http = inject(HttpClient);
  readonly workspaceId = input.required<string>();
  readonly gameId = input.required<string>();
  /** Whether the caller may change them (an editor of a workspace that may publish). */
  readonly canEdit = input(true);
  /** After a save: the game's details changed (a new metadata revision). */
  readonly saved = output<void>();

  protected readonly max = MAX_ACHIEVEMENTS;
  protected readonly maxName = MAX_ACHIEVEMENT_NAME;
  protected readonly maxDescription = MAX_ACHIEVEMENT_DESCRIPTION;
  protected readonly data = signal<StudioAchievements | null>(null);
  /** Gamelets can reference only saved definitions, never rows still being edited. */
  readonly savedAchievements = computed(() => this.data()?.achievements ?? []);
  protected readonly failed = signal(false);
  protected readonly editing = signal(false);
  protected readonly rows = signal<AchievementRow[]>([]);
  protected readonly saving = signal(false);
  protected readonly formError = signal('');
  private readonly originals = new Map<number, string>();
  private nextKey = 0;

  protected readonly valid = computed(() => {
    const rows = this.rows();
    return rows.length <= MAX_ACHIEVEMENTS && rows.every((row) => !rowProblem(row, rows));
  });
  protected readonly removedWithPlayers = computed(() => {
    const kept = new Set(this.rows().map((row) => row.id));
    return (this.data()?.achievements ?? []).filter((a) => a.players > 0 && !kept.has(a.id)).length;
  });

  constructor() {
    effect(() => {
      const url = this.url();
      untracked(() => void this.load(url));
    });
  }

  private url(): string {
    return `/api/workspaces/${encodeURIComponent(this.workspaceId())}/games/${encodeURIComponent(this.gameId())}/achievements`;
  }

  protected async load(url = this.url()): Promise<void> {
    try {
      this.data.set(await firstValueFrom(this.http.get<StudioAchievements>(url, inlineErrors())));
      this.failed.set(false);
    } catch {
      this.data.set(null);
      this.failed.set(true);
    }
  }

  hasEdits(): boolean {
    if (!this.editing()) return false;
    const saved = this.data()?.achievements ?? [];
    return (
      this.rows().length !== saved.length ||
      this.rows().some((row, index) => {
        const original = saved[index];
        return (
          row.id !== original.id ||
          row.name !== original.name ||
          row.description !== (original.description ?? '') ||
          row.hidden !== original.hidden
        );
      })
    );
  }

  protected startEditing(): void {
    this.originals.clear();
    this.rows.set(
      (this.data()?.achievements ?? []).map((a) => {
        const key = this.nextKey++;
        this.originals.set(key, a.id);
        return {
          key,
          id: a.id,
          name: a.name,
          description: a.description ?? '',
          hidden: a.hidden,
          players: a.players + a.previewPlayers,
        };
      })
    );
    this.formError.set('');
    this.editing.set(true);
  }

  protected cancel(): void {
    this.editing.set(false);
    this.formError.set('');
  }

  protected originalId(row: AchievementRow): string {
    return this.originals.get(row.key) ?? row.id;
  }

  protected problemOf(row: AchievementRow): string {
    // Only once the row has something in it, so a new row doesn't start in red.
    return row.id || row.name ? rowProblem(row, this.rows()) : '';
  }

  protected add(): void {
    this.rows.set([
      ...this.rows(),
      { key: this.nextKey++, id: '', name: '', description: '', hidden: false, players: 0 },
    ]);
  }

  protected patch(row: AchievementRow, change: Partial<AchievementRow>): void {
    this.rows.set(this.rows().map((r) => (r.key === row.key ? { ...r, ...change } : r)));
  }

  protected move(index: number, by: number): void {
    const rows = [...this.rows()];
    const [row] = rows.splice(index, 1);
    rows.splice(index + by, 0, row);
    this.rows.set(rows);
  }

  protected remove(row: AchievementRow): void {
    this.rows.set(this.rows().filter((r) => r.key !== row.key));
  }

  protected async save(): Promise<void> {
    if (!this.valid() || this.saving()) return;
    this.saving.set(true);
    this.formError.set('');
    try {
      const saved = await firstValueFrom(
        this.http.put<StudioAchievements>(
          this.url(),
          {
            achievements: this.rows().map((row) => ({
              id: row.id,
              name: row.name.trim(),
              description: row.description.trim() || null,
              hidden: row.hidden,
            })),
          },
          inlineErrors()
        )
      );
      this.data.set(saved);
      this.editing.set(false);
      this.saved.emit();
    } catch (error) {
      this.formError.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
