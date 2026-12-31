import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DOCUMENT, DestroyRef, computed, inject, signal } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { type Observable, firstValueFrom } from 'rxjs';
import type { WorkRelease } from './studio-work';

const SAVE_AFTER_MS = 2000;
const TRY_AGAIN_AFTER_MS = 15_000;
/** The server takes so many files a minute. A game that somebody opens can have more. */
const WAIT_MS = 10_000;

export interface Draft {
  content: object;
  /** The version it started from. */
  releaseId: string | null;
  /** The pictures and sounds that this version doesn't have, by their SHA-256. */
  files?: ReadonlyMap<string, Blob>;
  /** Attachments already held by this title. Keep their references without moving their bytes. */
  retained?: ReadonlySet<string>;
}

export interface StoredDraft {
  content: unknown;
  releaseId: string | null;
  revision: string;
  updatedAt: string;
  releaseRevision?: string;
  files?: string[];
}

/** Private to the editor. Never send the fingerprint (it contains unpublished text). */
export interface DraftSnapshot {
  readonly author: string;
  readonly base: string;
  readonly revision: string;
  readonly releaseRevision: string;
  readonly releaseId: string | null;
  readonly selection: string;
  readonly fingerprint: string;
}

interface WorkspaceDraft {
  draft: StoredDraft | null;
  releaseRevision: string | null;
}

/** A title's shared draft. Writes are serialized and conditional on both the draft and title history. */
export class DraftAutosave {
  readonly state = signal<'none' | 'saving' | 'saved' | 'failed' | 'conflict'>('none');
  readonly problem = signal('');
  readonly unsaved = computed(() => !['none', 'saved'].includes(this.state()));
  /** The pictures and sounds that are still on their way to the server. */
  readonly sending = signal(0);

  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly author = this.auth.userId();
  private title?: string;
  private revision: string | null = null;
  private releaseRevision: string | null = null;
  private kept: string | null = '';
  private readonly sent = new Set<string>();
  private timer?: ReturnType<typeof setTimeout>;
  private last: Promise<void> = Promise.resolve();
  private closed = false;
  private generation = 0;

  constructor(
    private readonly base: () => string,
    private readonly read: () => Draft | null,
    /** The version it started from is gone. From now on read names every file. */
    private readonly sendAll: () => void | Promise<void>
  ) {
    const document = inject(DOCUMENT);
    const hidden = () => {
      if (document.visibilityState === 'hidden' && this.timer) void this.flush();
    };
    document.addEventListener('visibilitychange', hidden);
    inject(DestroyRef).onDestroy(() => {
      this.close();
      document.removeEventListener('visibilitychange', hidden);
    });
  }

  /** Invalidate queued writes before clearing the screen on an account or workspace switch. */
  close(): void {
    this.closed = true;
    this.stopTimer();
    this.state.set('none');
  }

  private get address(): string {
    return this.base() + '/draft';
  }

  private active(generation = this.generation): boolean {
    this.title ??= this.base();
    return (
      !this.closed &&
      generation === this.generation &&
      this.base() === this.title &&
      !!this.author &&
      this.auth.userId() === this.author
    );
  }

  private stopTimer(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
  }

  private async fetch(): Promise<WorkspaceDraft> {
    const generation = this.generation;
    if (!this.active()) throw new Error('Reopen this title.');
    const response = await firstValueFrom(
      this.http.get<StoredDraft>(this.address, { ...inlineErrors(), observe: 'response' })
    );
    if (!this.active(generation)) throw new Error('Reopen this title.');
    const value = response.headers.get('X-Ayrport-Release-Revision');
    if (value !== null && !/^\d+$/.test(value)) throw new Error('Reopen this title.');
    return { draft: response.body, releaseRevision: value };
  }

  matches(revision: string | null, releaseRevision: string | null): boolean {
    return this.revision === revision && this.releaseRevision === releaseRevision;
  }

  get tracksReleases(): boolean {
    return this.releaseRevision !== null;
  }

  async open(): Promise<StoredDraft | null> {
    this.stopTimer();
    this.generation++;
    const { draft, releaseRevision } = await this.fetch();
    this.revision = draft?.revision ?? null;
    this.releaseRevision = releaseRevision;
    this.sent.clear();
    const hashes = draft?.files ?? [];
    this.kept = draft
      ? JSON.stringify([draft.content, draft.releaseId, [...new Set(hashes)].sort()])
      : '';
    const stale =
      draft?.releaseRevision != null &&
      releaseRevision !== null &&
      draft.releaseRevision !== releaseRevision;
    this.state.set(stale ? 'conflict' : draft ? 'saved' : 'none');
    this.problem.set('');
    return draft;
  }

  file(sha256: string): Promise<Blob> {
    if (!this.active() || !/^[a-f0-9]{64}$/.test(sha256))
      return Promise.reject(new Error('This file could not be opened.'));
    return this.patiently(() =>
      this.http.get(`${this.address}/files/${sha256}`, { ...inlineErrors(), responseType: 'blob' })
    );
  }

  /** Asks again after a while when it was too much at once. */
  private async patiently<T>(request: () => Observable<T>): Promise<T> {
    const generation = this.generation;
    for (;;) {
      try {
        return await firstValueFrom(request());
      } catch (error) {
        const busy = error instanceof HttpErrorResponse && error.status === 429;
        if (!busy || !this.active(generation)) throw error;
        await new Promise((resolve) => setTimeout(resolve, WAIT_MS));
        if (!this.active(generation)) throw error;
      }
    }
  }

  changed(): void {
    if (!this.active() || this.state() === 'conflict') return;
    if (!this.timer && !this.unsaved() && this.text(this.read()) === this.kept) return;
    if (this.state() !== 'failed') this.state.set('saving');
    this.timer ??= setTimeout(() => void this.flush(), SAVE_AFTER_MS);
  }

  /** The creator explicitly selected a release after seeing the replacement warning. */
  replaceWithVersion(): Promise<void> {
    this.state.set('saving');
    return this.flush();
  }

  /**
   * A version was made of this draft, so the counter goes up once. Another version at the same time still gives 409. `adopt`
   * makes it the version that the draft starts from, as the server did.
   */
  acceptOwnRelease(adopt: () => void): void {
    const clean = this.text(this.read()) === this.kept;
    adopt();
    if (clean) this.kept = this.text(this.read());
    if (this.releaseRevision !== null)
      this.releaseRevision = (BigInt(this.releaseRevision) + 1n).toString();
  }

  flush(): Promise<void> {
    this.stopTimer();
    const generation = this.generation;
    return (this.last = this.last.then(() => this.save(generation)));
  }

  /** Only report success for the exact selection and bytes we started saving. */
  async flushAndSnapshot(selection = ''): Promise<DraftSnapshot | null> {
    const draft = this.read();
    if (!draft || !this.active() || !this.author) return null;
    const fingerprint = this.text(draft);
    const generation = this.generation;
    await this.flush();
    if (!this.active(generation) || !this.revision || this.releaseRevision === null) return null;
    const snapshot = {
      author: this.author,
      base: this.base(),
      revision: this.revision,
      releaseRevision: this.releaseRevision,
      releaseId: draft.releaseId,
      selection,
      fingerprint,
    };
    return this.isCurrent(snapshot, selection) ? snapshot : null;
  }

  isCurrent(snapshot: DraftSnapshot, selection = ''): boolean {
    return (
      this.active() &&
      this.state() === 'saved' &&
      snapshot.author === this.author &&
      snapshot.base === this.base() &&
      snapshot.revision === this.revision &&
      snapshot.releaseRevision === this.releaseRevision &&
      snapshot.selection === selection &&
      snapshot.fingerprint === this.kept &&
      snapshot.fingerprint === this.text(this.read())
    );
  }

  /** A read tied to this snapshot detected a newer remote revision. Keep local edits for comparison. */
  conflictAt(snapshot: DraftSnapshot): void {
    if (!this.isCurrent(snapshot)) return;
    this.stopTimer();
    this.state.set('conflict');
  }

  /** Serialize a reviewed replacement with autosave. Do not put the suggestion into the editor
   * until the server accepts both conditions. Never replay an uncertain acceptance. */
  async accept(
    snapshot: DraftSnapshot,
    selection: () => string,
    replace: (original: Draft) => Draft,
    install: () => void
  ): Promise<boolean> {
    let accepted = false;
    const generation = this.generation;
    const save = async () => {
      if (!this.active(generation) || !this.isCurrent(snapshot, selection())) return;
      const next = replace(this.read()!);
      this.state.set('saving');
      try {
        await this.put(next, generation);
      } catch (error) {
        if (this.active(generation)) {
          this.stopTimer();
          this.problem.set(errorMessage(error));
          this.state.set(problemCode(error) === 'draft-conflict' ? 'conflict' : 'failed');
        }
        return;
      }
      if (!this.active(generation)) return;
      this.kept = this.text(next);
      if (
        this.text(this.read()) !== snapshot.fingerprint ||
        this.releaseRevision !== snapshot.releaseRevision ||
        selection() !== snapshot.selection
      ) {
        // The shared draft changed but the person kept typing. Preserve both for comparison.
        this.stopTimer();
        this.state.set('conflict');
        return;
      }
      install();
      this.state.set('saved');
      accepted = true;
    };
    await (this.last = this.last.then(save));
    return accepted;
  }

  leave(): Promise<void> {
    return this.state() === 'saving'
      ? Promise.race([this.flush(), new Promise<void>((done) => setTimeout(done, 5000))])
      : Promise.resolve();
  }

  /** Read for comparison without advancing the revision behind the editor's back. */
  async compare(): Promise<{
    mine: unknown;
    baseReleaseId: string | null;
    other: WorkspaceDraft;
    releases: WorkRelease[];
  }> {
    const generation = this.generation;
    const other = await this.fetch();
    const releases = await firstValueFrom(
      this.http.get<WorkRelease[]>(this.base() + '/releases', inlineErrors())
    );
    if (!this.active(generation)) throw new Error('Reopen this title.');
    // A build can finish after one that was created later. Keep every version available.
    const local = this.read();
    return { mine: local?.content, baseReleaseId: local?.releaseId ?? null, other, releases };
  }

  /** Replacing only what was compared means a third edit will still trigger a conflict. */
  async keepMine(compared?: WorkspaceDraft): Promise<void> {
    if (this.state() !== 'conflict' || !this.active()) return;
    try {
      const { draft, releaseRevision } = compared ?? (await this.fetch());
      this.revision = draft?.revision ?? null;
      this.releaseRevision = releaseRevision;
      this.kept = null;
      this.sent.clear();
      this.state.set('saving');
      await this.flush();
    } catch (error) {
      this.problem.set(errorMessage(error));
    }
  }

  private digests({ files, retained }: Draft): string[] {
    return [...new Set([...(files?.keys() ?? []), ...(retained ?? [])])].sort();
  }

  private text(draft: Draft | null): string {
    return draft ? JSON.stringify([draft.content, draft.releaseId, this.digests(draft)]) : '';
  }

  private async save(generation: number, retry = true): Promise<void> {
    if (!this.active(generation) || this.state() === 'conflict') return;
    const before = this.releaseRevision;
    try {
      const draft = this.read();
      const text = this.text(draft);
      if (text !== this.kept) {
        if (this.state() !== 'failed') this.state.set('saving');
        if (draft) await this.put(draft, generation);
        else await this.remove(generation);
        if (!this.active(generation)) return;
        this.kept = text;
      }
      this.problem.set('');
      // An editor effect may schedule a redundant save while this exact write is in flight.
      // Conversely, a queued flush may cancel the timer even though someone kept typing.
      const dirty = this.text(this.read()) !== text;
      if (!dirty) this.stopTimer();
      this.state.set(dirty ? 'saving' : draft ? 'saved' : 'none');
    } catch (error) {
      if (!this.active(generation)) return;
      // An in-flight write raced our own version. Retry with the same draft revision.
      if (retry && problemCode(error) === 'draft-conflict' && before !== this.releaseRevision)
        return this.save(generation, false);
      if (retry && problemCode(error) === 'draft-files-missing') {
        this.sent.clear();
        try {
          await this.sendAll();
          return this.save(generation, false);
        } catch (missing) {
          if (this.active(generation)) this.failed(missing);
          return;
        }
      }
      this.failed(error);
    }
  }

  private failed(error: unknown): void {
    if (problemCode(error) === 'draft-conflict') {
      this.stopTimer();
      this.state.set('conflict');
      return;
    }
    this.problem.set(errorMessage(error));
    this.state.set('failed');
    const { status } = error instanceof HttpErrorResponse ? error : { status: 0 };
    if (!this.closed && (status < 400 || status === 429 || status >= 500))
      this.timer ??= setTimeout(() => void this.flush(), TRY_AGAIN_AFTER_MS);
  }

  private conditions() {
    return {
      ...inlineErrors(),
      headers: { 'If-Ayrport-Release-Revision': this.releaseRevision ?? '0' },
    };
  }

  private async put(draft: Draft, generation: number): Promise<void> {
    const { content, releaseId, files } = draft;
    // Capture the condition before asynchronous file transfers.
    const options = this.conditions();
    let waiting = [...(files ?? [])].filter(([sha256]) => !this.sent.has(sha256));
    if (waiting.length) {
      // A version that somebody opens is on the server already, and a game's engine has 40 MB.
      const { missing } = await this.patiently(() =>
        this.http.post<{ missing: string[] }>(
          `${this.address}/files`,
          { files: waiting.map(([sha256]) => sha256) },
          inlineErrors()
        )
      );
      if (!this.active(generation)) return;
      const lacks = new Set(missing);
      for (const [sha256] of waiting) if (!lacks.has(sha256)) this.sent.add(sha256);
      waiting = waiting.filter(([sha256]) => lacks.has(sha256));
    }
    try {
      for (const [index, [sha256, file]] of waiting.entries()) {
        this.sending.set(waiting.length - index);
        await this.patiently(() =>
          this.http.put(`${this.address}/files/${sha256}`, file, inlineErrors())
        );
        if (!this.active(generation)) return;
        this.sent.add(sha256);
      }
    } finally {
      this.sending.set(0);
    }
    const { revision } = await firstValueFrom(
      this.http.put<{ revision: string }>(
        this.address,
        { content, releaseId, revision: this.revision, files: this.digests(draft) },
        options
      )
    );
    if (this.active(generation)) this.revision = revision;
  }

  private async remove(generation: number): Promise<void> {
    if (this.revision)
      await firstValueFrom(
        this.http.delete(
          `${this.address}?revision=${encodeURIComponent(this.revision)}`,
          this.conditions()
        )
      );
    if (this.active(generation)) this.revision = null;
  }
}
