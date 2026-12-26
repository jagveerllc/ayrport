import { Injectable } from '@angular/core';

/** Saves still on their way from titles that were just left. What reads progress next waits for them. */
@Injectable({ providedIn: 'root' })
export class LastSaves {
  private readonly pending = new Map<string, Promise<void>>();

  /** Settles when this title's last save is through, or without one the last save of every title. */
  async settled(titleId?: string): Promise<void> {
    if (titleId === undefined) await Promise.all(this.pending.values());
    else await this.pending.get(titleId);
  }

  add(titleId: string, save: Promise<void>): void {
    this.pending.set(titleId, save);
    void save.then(() => {
      if (this.pending.get(titleId) === save) this.pending.delete(titleId);
    });
  }
}
