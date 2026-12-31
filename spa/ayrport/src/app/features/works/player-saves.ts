import { computed, signal } from '@angular/core';
import { AUTOSAVE } from '@/core/autosave-store';
import type { SaveOutcome } from '@/core/player-bridge';

interface SaveStatus {
  label: string;
  detail: string;
  warning?: boolean;
  updatedAt?: string;
  device?: boolean;
}

const failures: Record<string, string> = {
  conflict: $localize`Save conflict`,
  'quota-exceeded': $localize`No room left`,
  'too-large': $localize`Save too large`,
  'sign-in-required': $localize`Sign in to save`,
  'rate-limited': $localize`Save delayed`,
};

const NOTHING_YET: SaveStatus = {
  label: $localize`Nothing saved yet`,
  detail: $localize`This game has not checked or saved your progress yet.`,
};

/** A save is confirmed only by the API or a committed device transaction. Never inspect work data. */
export class PlayerSaves {
  private readonly last = signal<SaveStatus>(NOTHING_YET);
  // Announce changes and failures, without repeating "Saving" on every periodic checkpoint.
  readonly announcement = computed(() => this.last().detail);
  private readonly writing = signal(0);
  private readonly backgroundWrites = signal(0);
  private readonly deleting = signal(false);
  private readonly failed = signal(false);
  private readonly readUnconfirmed = signal(false);
  readonly unconfirmed = computed(
    () =>
      this.failed() || this.readUnconfirmed() || this.writing() > 0 || this.backgroundWrites() > 0
  );
  /** A save failed, or the progress could not be read: leaving now may lose something. */
  readonly unsafe = computed(
    () => this.failed() || (this.readUnconfirmed() && !!this.last().warning)
  );
  readonly status = computed<SaveStatus>(() =>
    this.writing() > 0
      ? {
          label: this.deleting() ? $localize`Deleting…` : $localize`Saving…`,
          detail: $localize`Wait for the change to finish before closing the game.`,
        }
      : this.last()
  );
  readonly deviceRevision = signal<string | null>(null);
  private sequence = 0;
  private automatic = false;
  private play = 0;
  private awaiting = 0;
  private changed = 0;

  /** For the page's next play. Answers still on their way belong to the last one. */
  reset(): void {
    this.play++;
    this.last.set(NOTHING_YET);
    this.writing.set(0);
    this.backgroundWrites.set(0);
    this.failed.set(false);
    this.readUnconfirmed.set(false);
    this.deviceRevision.set(null);
    this.sequence = this.awaiting = this.changed = 0;
    this.automatic = false;
  }

  unavailable(): void {
    if (this.sequence) return;
    this.last.set({
      label: $localize`Saving off`,
      detail: $localize`Saving is unavailable for this session.`,
      warning: true,
    });
  }

  begin(slot: string, method: string, local: boolean): (outcome: SaveOutcome) => void {
    const auto = slot === AUTOSAVE;
    const write = method !== 'loadSave';
    const play = this.play;
    // Reading preferences or saving a record should never hide a missing checkpoint.
    if (!auto && this.automatic) {
      if (!write) return () => undefined;
      // Manual writes get the same navigation protection without changing the checkpoint badge.
      this.backgroundWrites.update((count) => count + 1);
      return () => {
        if (play !== this.play) return;
        this.backgroundWrites.update((count) => count - 1);
        this.changed = Date.now();
      };
    }
    // A conflict handler reads the remote version before asking the player to choose.
    // That read cannot confirm a failed or still-running local write.
    if (!write && (this.failed() || this.writing() > 0) && this.automatic === auto)
      return () => undefined;
    if (auto && !this.automatic) this.failed.set(false);
    this.automatic ||= auto;
    const id = ++this.sequence;
    if (write) {
      this.deleting.set(method === 'deleteSave');
      this.writing.update((count) => count + 1);
      this.changed = Date.now();
    } else {
      if (auto) this.readUnconfirmed.set(true);
      this.last.set({
        label: $localize`Checking…`,
        detail: $localize`Looking for an existing save.`,
      });
    }
    this.awaiting++;
    return (result) => {
      if (play !== this.play) return;
      this.awaiting--;
      if (write) this.writing.update((count) => count - 1);
      if (write || auto) this.changed = Date.now();
      if (id !== this.sequence) return;
      const failed = result && 'code' in result;
      if (write) this.failed.set(!!failed);
      // Works can accept input while waiting for an initial load to recover. Until it
      // succeeds they cannot safely submit the first change.
      if (auto) this.readUnconfirmed.set(!!failed && !write);
      if (failed) {
        this.last.set({
          label:
            failures[result.code] ??
            (method === 'deleteSave'
              ? $localize`Delete failed`
              : write
                ? $localize`Not saved`
                : $localize`Load failed`),
          detail:
            result.code === 'conflict'
              ? $localize`Another session changed this save. Reopen the game to load the latest version.`
              : local
                ? $localize`Device storage failed. Check browser storage permissions and space.`
                : $localize`Your progress is unconfirmed. Check your connection and available save slots.`,
          warning: true,
        });
      } else if (result) {
        if (local) this.deviceRevision.set(result.revision);
        this.last.set({
          label: !write
            ? $localize`Save found`
            : local
              ? $localize`Saved on this device`
              : $localize`Saved to your account`,
          detail: local
            ? $localize`Saved on this device only. Anyone using this browser can resume it.`
            : $localize`Last confirmed save in your account.`,
          updatedAt: result.updatedAt,
          device: local,
        });
      } else {
        if (local) this.deviceRevision.set(null);
        this.last.set({
          label: !auto
            ? NOTHING_YET.label
            : local
              ? $localize`Progress stays on this device`
              : $localize`Progress saves to your account`,
          detail: $localize`The game has not saved any progress yet.`,
        });
      }
    };
  }

  /** A settled write can immediately cause the frame to send a newer queued snapshot. */
  needsWait(): boolean {
    return this.awaiting > 0 || this.backgroundWrites() > 0 || Date.now() - this.changed < 200;
  }

  shouldFlush(): boolean {
    return this.automatic || this.unconfirmed();
  }
}
