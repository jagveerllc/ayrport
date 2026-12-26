import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { LoadErrorComponent, ToastService } from '@jagveerllc/platform/ui';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import type { MySave } from '@/api/types';
import { PlayerDataApi } from './player-data-api';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

/** One game's saves, most recently saved game first. */
interface SavedGame {
  gameId: string;
  gameTitle: string;
  saves: MySave[];
  updatedAt: string;
}

/** What the confirmation dialog is about to delete. */
type PendingDelete =
  { kind: 'slot'; save: MySave } | { kind: 'game'; game: SavedGame } | { kind: 'all' };

/**
 * `/me/saves`: the signed-in player's cloud saves, grouped by game. Each slot, each game's saves, or
 * all of them can be downloaded as JSON or deleted, also after a game went offline, was hidden or retired: saves
 * belong to the player. Deleting everything else Ayrport keeps about them is on `/me/data`.
 */
@Component({
  selector: 'app-my-saves',
  imports: [LoadErrorComponent, RegionDatePipe, RouterLink, ConfirmDialogComponent],
  template: `
    <section class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title" i18n>My cloud saves</h1>
          <p class="page-subtitle" i18n>
            Download or delete your saves at any time, even after a title goes offline.
          </p>
        </div>
      </div>
      @if (loading()) {
        <p class="text-fg-2" role="status" i18n>Loading saves…</p>
      } @else if (error()) {
        <app-load-error data-testid="saves-error" [message]="error()" (retry)="reload()" />
      } @else {
        <div class="flex flex-wrap items-center justify-between gap-3">
          <h2 class="section-title" i18n>Saved progress</h2>
          @if (games().length > 0) {
            <div class="flex flex-wrap gap-2">
              <button
                type="button"
                class="btn btn-secondary"
                (click)="download()"
                [disabled]="busy()"
                data-testid="download-all"
              >
                @if (downloading() === 'all') {
                  <ng-container i18n>Preparing download…</ng-container>
                } @else {
                  <ng-container i18n>Download all saves</ng-container>
                }
              </button>
              <button
                type="button"
                class="btn btn-danger-subtle"
                (click)="pending.set({ kind: 'all' })"
                [disabled]="busy()"
                data-testid="delete-all"
                i18n
              >
                Delete all saves
              </button>
            </div>
          }
        </div>
        @if (games().length === 0) {
          <div class="panel empty-state mt-6" data-testid="no-saves">
            <p class="empty-title" i18n>No cloud saves yet</p>
            <p class="empty-text" i18n>
              Your progress shows up here once you play a game or read a story that saves it.
            </p>
          </div>
        } @else {
          @if (cut()) {
            <p class="mt-3 max-w-2xl text-sm text-fg-2" data-testid="saves-cut" i18n>
              These are the 500 you saved last. Downloading or deleting all saves includes the older
              ones too.
            </p>
          }
          <div class="mt-6 space-y-5">
            @for (game of games(); track game.gameId) {
              <article class="card" [attr.aria-labelledby]="'game-' + game.gameId">
                <div class="flex flex-wrap items-start justify-between gap-4">
                  <div class="min-w-0">
                    <h3 class="card-title" [id]="'game-' + game.gameId">{{ game.gameTitle }}</h3>
                    <p class="mt-1 text-sm text-fg-3">
                      @if (game.saves[0].kind === 'story') {
                        <ng-container i18n>Story</ng-container> ·
                      }
                      <ng-container i18n
                        >Last saved {{ game.updatedAt | regionDate: 'dateTime' }}</ng-container
                      >
                    </p>
                  </div>
                  <div class="flex flex-wrap gap-2">
                    <button
                      type="button"
                      class="btn btn-sm btn-ghost"
                      (click)="download(game)"
                      [disabled]="busy()"
                      [attr.aria-label]="labels.download(game.gameTitle)"
                    >
                      @if (downloading() === game.gameId) {
                        <ng-container i18n>Preparing…</ng-container>
                      } @else {
                        <ng-container i18n>Download</ng-container>
                      }
                    </button>
                    <button
                      type="button"
                      class="btn btn-sm btn-ghost text-danger-fg"
                      (click)="pending.set({ kind: 'game', game })"
                      [disabled]="busy()"
                      [attr.aria-label]="labels.remove(game.gameTitle)"
                      i18n
                    >
                      Delete all
                    </button>
                  </div>
                </div>
                <ul
                  class="mt-4 divide-y divide-line"
                  [attr.aria-labelledby]="'game-' + game.gameId"
                >
                  @for (save of game.saves; track save.slot) {
                    <li class="flex flex-wrap items-center justify-between gap-3 py-3">
                      <p class="text-sm text-fg-2" i18n>
                        Slot <span class="font-mono text-fg">{{ save.slot }}</span> · Updated
                        {{ save.updatedAt | regionDate: 'dateTime' }}
                      </p>
                      <span class="flex items-center gap-4">
                        <button
                          type="button"
                          class="text-sm font-medium text-accent-fg"
                          (click)="downloadSlot(save)"
                          [disabled]="busy()"
                          [attr.aria-label]="labels.downloadSlot(save.slot, game.gameTitle)"
                        >
                          @if (downloading() === key(save)) {
                            <ng-container i18n>Preparing…</ng-container>
                          } @else {
                            <ng-container i18n>Download</ng-container>
                          }
                        </button>
                        <button
                          type="button"
                          class="text-sm font-medium text-danger-fg"
                          (click)="pending.set({ kind: 'slot', save })"
                          [disabled]="busy()"
                          [attr.aria-label]="labels.removeSlot(save.slot, game.gameTitle)"
                          [attr.data-testid]="'delete-' + key(save)"
                          i18n
                        >
                          Delete
                        </button>
                      </span>
                      @if (conflicts()[key(save)]) {
                        <p class="w-full text-sm text-danger-fg" role="alert">
                          <ng-container i18n
                            >This save changed since the list was loaded.</ng-container
                          >
                          <button type="button" class="link" (click)="reload()" i18n>
                            Refresh the list
                          </button>
                        </p>
                      }
                    </li>
                  }
                </ul>
              </article>
            }
          </div>
        }
        <div class="card mt-10" data-testid="your-data">
          <h2 class="section-title" i18n>All your Ayrport data</h2>
          <p class="mt-2 text-sm text-fg-2" i18n>
            Saves are one part of what Ayrport keeps about you. To delete all of it, go to
            <a routerLink="/me/data" class="link">Your data</a>.
          </p>
        </div>
      }
      @if (pending(); as target) {
        <app-confirm-dialog
          [title]="dialogTitle(target)"
          [message]="dialogMessage(target)"
          [confirmLabel]="dialogConfirm(target)"
          [busy]="deleting()"
          (confirmed)="confirmDelete(target)"
          (cancelled)="pending.set(null)"
        />
      }
    </section>
  `,
})
export class MySavesPage implements OnInit {
  private readonly api = inject(PlayerDataApi);
  private readonly document = inject(DOCUMENT);
  private readonly toast = inject(ToastService);
  /** What the buttons of a list say to a screen reader, which hears them without the row around them. */
  protected readonly labels = {
    download: (title: string) => $localize`Download saves for ${title}:title:`,
    remove: (title: string) => $localize`Delete all saves for ${title}:title:`,
    downloadSlot: (slot: string, title: string) =>
      $localize`Download slot ${slot}:slot: of ${title}:title:`,
    removeSlot: (slot: string, title: string) =>
      $localize`Delete slot ${slot}:slot: of ${title}:title:`,
  };
  protected readonly loading = signal(true);
  protected readonly error = signal('');
  protected readonly saves = signal<MySave[]>([]);
  /** The list has as many slots as the server sends, so there may be older ones. */
  protected readonly cut = signal(false);
  /** `all`, a game id, or null: which download is being prepared. */
  protected readonly downloading = signal<string | null>(null);
  protected readonly pending = signal<PendingDelete | null>(null);
  protected readonly deleting = signal(false);
  /** Slots whose delete was refused because they changed since the list was loaded. */
  protected readonly conflicts = signal<Record<string, boolean>>({});
  protected readonly busy = computed(() => this.deleting() || this.downloading() !== null);

  /** The saves grouped by game, the most recently saved game first; slots by name. */
  protected readonly games = computed<SavedGame[]>(() => {
    const byGame = new Map<string, SavedGame>();
    for (const save of this.saves()) {
      const game = byGame.get(save.gameId);
      if (!game) {
        byGame.set(save.gameId, {
          gameId: save.gameId,
          gameTitle: save.gameTitle,
          saves: [save],
          updatedAt: save.updatedAt,
        });
      } else {
        game.saves.push(save);
        if (save.updatedAt > game.updatedAt) game.updatedAt = save.updatedAt;
      }
    }
    const games = [...byGame.values()];
    for (const game of games) game.saves.sort((a, b) => a.slot.localeCompare(b.slot));
    return games.sort((a, b) => b.updatedAt.localeCompare(a.updatedAt));
  });

  ngOnInit(): void {
    void this.load();
  }

  protected key(save: MySave): string {
    return `${save.gameId}:${save.slot}`;
  }

  protected reload(): void {
    void this.load();
  }

  private async load(): Promise<void> {
    this.loading.set(true);
    this.error.set('');
    this.conflicts.set({});
    try {
      const saves = await firstValueFrom(this.api.list());
      this.saves.set(saves);
      this.cut.set(saves.length >= 500);
    } catch {
      this.error.set($localize`Your saves could not be loaded. Please try again.`);
    } finally {
      this.loading.set(false);
    }
  }

  /** Downloads every save, or one game's, as JSON. */
  protected async download(game?: SavedGame): Promise<void> {
    if (this.busy()) return;
    this.downloading.set(game?.gameId ?? 'all');
    try {
      const blob = await firstValueFrom(this.api.export(game?.gameId));
      this.saveFile(
        blob,
        game ? `ayrport-saves-${game.gameId.replace(/-/g, '')}.json` : 'ayrport-saves.json'
      );
    } catch {
      this.toast.error(
        game
          ? $localize`The saves for ${game.gameTitle}:gameTitle: could not be downloaded. Please try again.`
          : $localize`Your saves could not be downloaded. Please try again.`
      );
    } finally {
      this.downloading.set(null);
    }
  }

  /** Reads one slot (`GET /api/me/saves/{gameId}/{slot}`) and downloads it as JSON, with what it belongs to. */
  protected async downloadSlot(save: MySave): Promise<void> {
    if (this.busy()) return;
    this.downloading.set(this.key(save));
    try {
      const stored = await firstValueFrom(this.api.read(save));
      const file = {
        gameId: save.gameId,
        gameTitle: save.gameTitle,
        slot: save.slot,
        revision: stored.revision,
        updatedAt: stored.updatedAt,
        data: stored.data,
      };
      this.saveFile(
        new Blob([JSON.stringify(file, null, 2)], { type: 'application/json' }),
        `ayrport-save-${save.gameId.replace(/-/g, '')}-${save.slot}.json`
      );
    } catch {
      this.toast.error(
        $localize`Slot ${save.slot}:slot: of ${save.gameTitle}:gameTitle: could not be downloaded. Please try again.`
      );
    } finally {
      this.downloading.set(null);
    }
  }

  private saveFile(blob: Blob, name: string): void {
    const view = this.document.defaultView;
    if (!view) throw new Error('Download unavailable');
    const url = view.URL.createObjectURL(blob);
    const link = this.document.createElement('a');
    link.href = url;
    link.download = name;
    this.document.body.appendChild(link);
    link.click();
    link.remove();
    view.setTimeout(() => view.URL.revokeObjectURL(url), 1000);
  }

  protected dialogTitle(target: PendingDelete): string {
    switch (target.kind) {
      case 'slot':
        return $localize`Delete this save?`;
      case 'game':
        return $localize`Delete every save for ${target.game.gameTitle}:gameTitle:?`;
      case 'all':
        return $localize`Delete all your saves?`;
    }
  }

  protected dialogMessage(target: PendingDelete): string {
    switch (target.kind) {
      case 'slot':
        return $localize`Slot ${target.save.slot}:slot: of ${target.save.gameTitle}:gameTitle: will be deleted permanently.`;
      case 'game':
        return this.withOlder(
          $localize`They will be deleted permanently. Download them first if you might want them back.`
        );
      case 'all':
        return this.withOlder(
          $localize`Every game save and story bookmark in your account will be deleted permanently. Download them first if you might want them back.`
        );
    }
  }

  private withOlder(message: string): string {
    return this.cut()
      ? `${message} ${$localize`This includes older saves that the list doesn't show.`}`
      : message;
  }

  protected dialogConfirm(target: PendingDelete): string {
    return target.kind === 'slot' ? $localize`Delete save` : $localize`Delete saves`;
  }

  protected async confirmDelete(target: PendingDelete): Promise<void> {
    if (this.deleting() || this.pending() !== target) return;
    this.deleting.set(true);
    const request: Observable<void> =
      target.kind === 'slot'
        ? this.api.deleteSlot(target.save)
        : target.kind === 'game'
          ? this.api.deleteGame(target.game.gameId)
          : this.api.deleteAll();
    try {
      await firstValueFrom(request);
      this.saves.update((saves) =>
        saves.filter((save) =>
          target.kind === 'slot'
            ? this.key(save) !== this.key(target.save)
            : target.kind === 'game'
              ? save.gameId !== target.game.gameId
              : false
        )
      );
      this.toast.success(
        target.kind === 'slot'
          ? $localize`Deleted slot ${target.save.slot}:slot: of ${target.save.gameTitle}:gameTitle:.`
          : target.kind === 'game'
            ? $localize`Deleted every save for ${target.game.gameTitle}:gameTitle:.`
            : $localize`Deleted all your saves.`
      );
    } catch (error) {
      if (target.kind === 'slot' && error instanceof HttpErrorResponse && error.status === 412) {
        this.conflicts.update((conflicts) => ({ ...conflicts, [this.key(target.save)]: true }));
      } else {
        this.toast.error($localize`The saves could not be deleted. Please try again.`);
      }
    } finally {
      this.pending.set(null);
      this.deleting.set(false);
    }
  }
}
