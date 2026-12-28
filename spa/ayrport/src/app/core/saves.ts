import { HttpClient, type HttpErrorResponse } from '@angular/common/http';
import { effect, inject, signal, untracked } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { inlineErrors, isNotFound } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { Instance } from './instance';

/** The most that a browser keeps of one kind of thing, and the most that the server names at once. */
const MOST = 100;

function readIds(key: string): string[] {
  try {
    const ids: unknown = JSON.parse(localStorage.getItem(key) ?? '[]');
    return Array.isArray(ids)
      ? ids.filter((x) => typeof x === 'string' && /^[a-f0-9-]{36}$/i.test(x)).slice(0, MOST)
      : [];
  } catch {
    return [];
  }
}

/**
 * What somebody saved to come back to, the latest first. It is kept with their account, or in this browser until they sign
 * in. Then they can bring along what the browser has.
 */
export abstract class Saves<T extends { id: string }> {
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly key: string;
  readonly saved = signal<T[]>([]);
  /** What this browser has. */
  readonly guest = signal<string[]>([]);
  readonly error = signal('');
  readonly busy = signal(false);
  /** The list is on its way. */
  readonly loading = signal(true);
  private generation = 0;

  /**
   * @param name what the browser keeps them under
   * @param path the account's list. An item is at its `/{id}`.
   * @param resolve answers a list of IDs with what there is to show of each
   * @param failed says that the list didn't load
   */
  protected constructor(
    name: string,
    private readonly path: string,
    private readonly resolve: string,
    private readonly failed: string
  ) {
    this.key = `ayrport.${inject(Instance).id}.${name}`;
    this.guest.set(readIds(this.key));
    effect(() => {
      const user = this.auth.userId();
      const loading = this.auth.loading();
      untracked(() => {
        this.saved.set([]);
        this.error.set('');
        this.loading.set(true);
        this.generation++;
        if (!loading) void this.reload(user);
      });
    });
  }

  has(id: string): boolean {
    return this.saved().some((item) => item.id === id);
  }

  async toggle(item: T): Promise<void> {
    if (this.busy()) return;
    const user = this.auth.userId();
    const saved = this.has(item.id);
    this.busy.set(true);
    this.error.set('');
    this.generation++;
    try {
      if (user) {
        const url = `${this.path}/${item.id}`;
        await firstValueFrom(
          saved ? this.http.delete(url, inlineErrors()) : this.http.put(url, {}, inlineErrors())
        );
      } else {
        const ids = this.guest().filter((id) => id !== item.id);
        if (!saved) ids.unshift(item.id);
        if (ids.length > MOST) throw new Error();
        this.keep(ids);
      }
      if (user === this.auth.userId())
        this.saved.update((items) =>
          saved ? items.filter(({ id }) => id !== item.id) : [item, ...items]
        );
    } catch {
      this.error.set($localize`Could not change what you saved. Please try again.`);
    } finally {
      this.busy.set(false);
      // The list was on its way, and what it says is older than this.
      if (this.loading() && user === this.auth.userId()) void this.reload(user);
    }
  }

  /** Shows what changed about them meanwhile. */
  refresh(): Promise<void> {
    return this.reload(this.auth.userId());
  }

  /** Moves what the browser has to the account. */
  async import(): Promise<void> {
    const user = this.auth.userId();
    if (!user || this.busy() || !this.guest().length) return;
    this.busy.set(true);
    this.error.set('');
    try {
      for (const id of this.guest()) {
        if (this.auth.userId() !== user) return;
        try {
          await firstValueFrom(this.http.put(`${this.path}/${id}`, {}, inlineErrors()));
        } catch (error) {
          // It is gone, so there is nothing left to bring along.
          if (!isNotFound(error as HttpErrorResponse)) throw error;
        }
        if (this.auth.userId() !== user) return;
        this.keep(this.guest().filter((other) => other !== id));
      }
    } catch {
      this.error.set(
        $localize`Some of it could not be imported. What is left is still in this browser.`
      );
    } finally {
      this.busy.set(false);
      if (user === this.auth.userId()) void this.reload(user);
    }
  }

  private keep(ids: string[]): void {
    localStorage.setItem(this.key, JSON.stringify(ids));
    this.guest.set(ids);
  }

  private async reload(user: string | null): Promise<void> {
    const generation = ++this.generation;
    try {
      const items =
        user || this.guest().length
          ? await firstValueFrom(
              user
                ? this.http.get<T[]>(this.path, inlineErrors())
                : this.http.post<T[]>(this.resolve, this.guest(), inlineErrors())
            )
          : [];
      if (generation === this.generation) this.saved.set(items);
    } catch {
      if (generation === this.generation) this.error.set(this.failed);
    } finally {
      if (generation === this.generation) this.loading.set(false);
    }
  }
}
