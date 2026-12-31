import { computed, signal } from '@angular/core';
import { RequestError, type SaveInfo, type Services } from '@jagveerllc/ayrport-player/messages';

type Saves = NonNullable<Services['saves']>;

interface SaveStatus {
  label: string;
  detail: string;
  warning?: boolean;
  savedAt?: string;
  device?: boolean;
}

const failures: Record<string, string> = {
  conflict: $localize`Save conflict`,
  full: $localize`No room left`,
  'too-large': $localize`Save too large`,
  busy: $localize`Save delayed`,
};

const NOTHING_YET: SaveStatus = {
  label: $localize`Nothing saved yet`,
  detail: $localize`Your progress has not been checked or saved yet.`,
};

/**
 * What the page says about a play's progress. A save is confirmed only by the account or by the browser's own store. It
 * never looks at what a work saves.
 */
export class PlayerSaves {
  /** Whether the work saves at all. For one that doesn't, the page says nothing about it. */
  readonly used = signal(false);
  private readonly last = signal<SaveStatus>(NOTHING_YET);
  /** Changes and failures are read out, but not "Saving…" at every step of a game. */
  readonly announcement = computed(() => this.last().detail);
  private readonly writing = signal(0);
  private readonly deleting = signal(false);
  /** The slots whose last change didn't get through. */
  private readonly failed = signal<ReadonlySet<string>>(new Set());
  private readonly unread = signal(false);
  /** A save failed, or the progress could not be read: leaving now may lose something. */
  readonly unsafe = computed(() => this.failed().size > 0 || this.unread());
  readonly unconfirmed = computed(() => this.unsafe() || this.writing() > 0);
  /** There is progress that is only in this browser. */
  readonly onDevice = signal(false);
  readonly status = computed<SaveStatus>(() =>
    this.writing() > 0
      ? {
          label: this.deleting() ? $localize`Deleting…` : $localize`Saving…`,
          detail: $localize`Wait for the change to finish before you close the page.`,
        }
      : this.last()
  );
  private play = 0;
  private reads = 0;
  private changed = 0;

  /** For the page's next play. Answers still on their way belong to the last one. */
  reset(): void {
    this.play++;
    this.last.set(NOTHING_YET);
    this.writing.set(0);
    this.failed.set(new Set());
    this.unread.set(false);
    this.onDevice.set(false);
    this.changed = 0;
  }

  unavailable(): void {
    if (!this.used()) return;
    this.last.set({
      label: $localize`Saving off`,
      detail: $localize`Saving is unavailable for this session.`,
      warning: true,
    });
  }

  /** The same saves, whose changes this page then shows. */
  watch(saves: Saves, { device }: { device: boolean }): Saves {
    return {
      list: () => saves.list(),
      load: (slot) => this.read(device, () => saves.load(slot)),
      save: (slot, data, revision) =>
        this.write(slot, device, false, () => saves.save(slot, data, revision)),
      delete: (slot, revision) =>
        this.write(slot, device, true, () => saves.delete(slot, revision)),
    };
  }

  /** A work can save again as soon as the save before that is through. */
  needsWait(): boolean {
    return this.writing() > 0 || Date.now() - this.changed < 200;
  }

  private async read<T extends SaveInfo | null>(
    device: boolean,
    load: () => T | Promise<T>
  ): Promise<T> {
    const { play } = this;
    const read = ++this.reads;
    // What a work reads says nothing about a change that failed or is on its way.
    const shows = () =>
      play === this.play && read === this.reads && !this.writing() && !this.failed().size;
    try {
      const save = await load();
      if (play === this.play) this.unread.set(false);
      if (save && device && play === this.play) this.onDevice.set(true);
      if (shows()) this.last.set(save ? this.found(save, device) : this.empty(device));
      return save;
    } catch (error) {
      if (play === this.play) this.unread.set(true);
      if (shows()) this.last.set(this.failure(error, device, $localize`Load failed`));
      throw error;
    }
  }

  private async write<T extends SaveInfo | void>(
    slot: string,
    device: boolean,
    deletes: boolean,
    change: () => T | Promise<T>
  ): Promise<T> {
    const { play } = this;
    this.deleting.set(deletes);
    this.writing.update((count) => count + 1);
    const settle = (failed: boolean, status: SaveStatus) => {
      if (play !== this.play) return;
      this.writing.update((count) => count - 1);
      this.changed = Date.now();
      this.failed.update((slots) => {
        const next = new Set(slots);
        if (failed) next.add(slot);
        else next.delete(slot);
        return next;
      });
      // One slot that is safe doesn't hide another one that isn't.
      if (failed || !this.failed().size) this.last.set(status);
    };
    try {
      const saved = await change();
      if (device && !deletes && play === this.play) this.onDevice.set(true);
      settle(
        false,
        saved ? this.confirmed(saved, device) : { ...this.empty(device), label: NOTHING_YET.label }
      );
      return saved;
    } catch (error) {
      const label = deletes ? $localize`Delete failed` : $localize`Not saved`;
      settle(true, this.failure(error, device, label));
      throw error;
    }
  }

  private found(save: SaveInfo, device: boolean): SaveStatus {
    return { ...this.confirmed(save, device), label: $localize`Save found` };
  }

  private confirmed({ savedAt }: SaveInfo, device: boolean): SaveStatus {
    return {
      label: device ? $localize`Saved on this device` : $localize`Saved to your account`,
      detail: device
        ? $localize`Saved on this device only. Anyone using this browser can resume it.`
        : $localize`Last confirmed save in your account.`,
      savedAt,
      device,
    };
  }

  private empty(device: boolean): SaveStatus {
    return {
      label: device
        ? $localize`Progress stays on this device`
        : $localize`Progress saves to your account`,
      detail: $localize`No progress has been saved yet.`,
    };
  }

  private failure(error: unknown, device: boolean, label: string): SaveStatus {
    const code = error instanceof RequestError ? error.code : '';
    return {
      label: failures[code] ?? label,
      detail:
        code === 'conflict'
          ? $localize`Your progress was also saved somewhere else. Choose which one to keep if you are asked, or reload the page for the newer one.`
          : device
            ? $localize`Device storage failed. Check browser storage permissions and space.`
            : $localize`Your progress is unconfirmed. Check your connection and available save slots.`,
      warning: true,
    };
  }
}
