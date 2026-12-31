import { HttpClient } from '@angular/common/http';
import { DOCUMENT, DestroyRef, inject, signal } from '@angular/core';
import { inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { type Launch, checkLaunch } from '@/core/work/launch';
import type { DraftAutosave } from '../studio/draft-autosave';
import { reasonOf } from './reason';

/** One start of the draft, which is no version yet. */
export type DraftTest = Omit<Launch, 'releaseId'> & { releaseId: null };

/**
 * The saved draft as it plays, under the player's rules. The server starts it: it has every file already. No address of a
 * start is kept in the browser's storage.
 */
export class DraftPreview {
  private readonly http = inject(HttpClient);
  private readonly origin = inject(DOCUMENT).location.origin;
  private readonly running = signal<{ base: string; test: DraftTest } | null>(null);
  readonly test = () => this.running()?.test ?? null;
  readonly starting = signal(false);
  /** Why it doesn't play: mostly something that the draft still needs. */
  readonly problem = signal('');
  private generation = 0;

  constructor(
    private readonly draft: Pick<DraftAutosave, 'flushAndSnapshot' | 'isCurrent' | 'conflictAt'>
  ) {
    inject(DestroyRef).onDestroy(() => void this.stop());
  }

  async stop(): Promise<void> {
    this.generation++;
    this.starting.set(false);
    const running = this.running();
    this.running.set(null);
    if (running) await this.end(running.base, running.test);
  }

  /** Starts what is saved now, in the place of what runs. A later start or stop wins. */
  async start(): Promise<void> {
    const generation = ++this.generation;
    const latest = () => this.generation === generation;
    this.starting.set(true);
    this.problem.set('');
    try {
      const snapshot = await this.draft.flushAndSnapshot();
      if (!snapshot || !latest()) return;
      const { base, revision, releaseRevision } = snapshot;
      const test = await firstValueFrom(
        this.http.post<DraftTest>(base + '/builds', { revision, releaseRevision }, inlineErrors())
      ).catch((error: unknown) => {
        if (problemCode(error) === 'draft-conflict') this.draft.conflictAt(snapshot);
        throw error;
      });
      try {
        checkLaunch(test, this.origin);
      } catch (error) {
        await this.end(base, test);
        throw error;
      }
      const before = this.running();
      if (latest()) this.running.set({ base, test });
      const old = latest() ? before : { base, test };
      if (old) await this.end(old.base, old.test);
    } catch (error) {
      if (!latest()) return;
      this.problem.set(reasonOf(error));
      const before = this.running();
      this.running.set(null);
      if (before) await this.end(before.base, before.test);
    } finally {
      if (latest()) this.starting.set(false);
    }
  }

  private async end(base: string, { launchId }: DraftTest): Promise<void> {
    try {
      await firstValueFrom(
        this.http.delete(base + '/builds/' + encodeURIComponent(launchId), inlineErrors())
      );
    } catch {
      // The server ends it by itself too, and looks at the title and its draft for every file.
    }
  }
}
