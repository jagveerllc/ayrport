import { HttpClient } from '@angular/common/http';
import { DOCUMENT, DestroyRef, inject, signal } from '@angular/core';
import { inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { type Launch, checkLaunch } from '@/core/work/launch';
import type { DraftAutosave } from '../studio/draft-autosave';
import { Note } from './note';
import { reasonOf } from './reason';

/** One start of the draft, which is no version yet. */
export type DraftTest = Omit<Launch, 'releaseId'> & { releaseId: null };

const SILENT =
  'It didn’t answer when it played here last, so it waits for you. Look for a loop that never ends.';
/** A work that said nothing for this long isn't just slow to load when its page goes away. */
const PATIENCE_MS = 3000;

/**
 * The saved draft as it plays, under the player's rules. The server starts it: it has every file already. No address of a
 * start is kept in the browser's storage.
 *
 * Firefox and Safari run the work in the same process as this page, so that a loop without end in it stops Studio, too. Then
 * nothing here runs any more. While a work plays, the browser therefore keeps a note that says so. A page that ends as it should
 * takes the note away, and one that finds it starts nothing by itself: its maker can repair the file first.
 */
export class DraftPreview {
  private readonly http = inject(HttpClient);
  private readonly document = inject(DOCUMENT);
  private readonly origin = this.document.location.origin;
  private readonly running = signal<{ base: string; test: DraftTest } | null>(null);
  readonly test = () => this.running()?.test ?? null;
  readonly starting = signal(false);
  /** Why it doesn't play: mostly something that the draft still needs. */
  readonly problem = signal('');
  /** Why it doesn't start by itself, but only when somebody says so. */
  readonly held = signal('');
  private readonly note: Note;
  private generation = 0;
  /** When what plays now was started, or null once it gave a sign of life. */
  private waiting: number | null = null;

  constructor(
    private readonly draft: Pick<DraftAutosave, 'flushAndSnapshot' | 'isCurrent' | 'conflictAt'>,
    work: string
  ) {
    this.note = new Note('preview', work);
    if (this.note.read() !== null) this.held.set(SILENT);
    const away = new AbortController();
    const leave = () => this.running() && !this.silent() && this.note.write(null);
    this.document.defaultView?.addEventListener('pagehide', leave, away);
    this.document.addEventListener(
      'visibilitychange',
      () => (this.document.hidden ? leave() : this.running() && this.note.write('plays')),
      away
    );
    inject(DestroyRef).onDestroy(() => {
      away.abort();
      void this.stop();
    });
  }

  /** Ends what plays. It starts again only when somebody says so, who reads this reason, also after the page was opened again. */
  hold(reason: string): void {
    void this.stop();
    this.held.set(reason);
    this.note.write('plays');
  }

  /** The work is there, or says that it loads. */
  answered(): void {
    this.waiting = null;
  }

  private silent(): boolean {
    return this.waiting !== null && Date.now() - this.waiting > PATIENCE_MS;
  }

  private show(running: { base: string; test: DraftTest }): void {
    this.waiting = Date.now();
    this.note.write('plays');
    this.running.set(running);
  }

  async stop(): Promise<void> {
    this.generation++;
    this.starting.set(false);
    const running = this.running();
    if (!running) return;
    if (this.silent()) this.held.set(SILENT);
    else this.note.write(null);
    this.running.set(null);
    await this.end(running.base, running.test);
  }

  /** Starts what is saved now, in the place of what runs. A later start or stop wins. */
  async start(): Promise<void> {
    const generation = ++this.generation;
    const latest = () => this.generation === generation;
    this.starting.set(true);
    this.problem.set('');
    this.held.set('');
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
      if (latest()) this.show({ base, test });
      const old = latest() ? before : { base, test };
      if (old) await this.end(old.base, old.test);
    } catch (error) {
      if (!latest()) return;
      this.problem.set(reasonOf(error));
      const before = this.running();
      this.running.set(null);
      if (before && !this.silent()) this.note.write(null);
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
