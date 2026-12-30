import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DOCUMENT, DestroyRef, computed, inject, signal } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';

const SAVE_AFTER_MS = 2000;
const TRY_AGAIN_AFTER_MS = 15_000;

/** What is being written and no version has. */
export interface Draft {
  content: object;
  /** The version it started from. */
  releaseId: string | null;
  /** The pictures and sounds that this version doesn't have, by their SHA-256. */
  files?: ReadonlyMap<string, Blob>;
}

export interface StoredDraft {
  content: unknown;
  releaseId: string | null;
  revision: string;
  updatedAt: string;
}

/**
 * Keeps what somebody writes in the workspace, a moment after they wrote it. The editor calls `changed()` and gives what
 * there is to keep with `read`: nothing once a version has it, which removes the draft. Two people, or one in two tabs,
 * never write over each other unseen: the second learns of it (`conflict`) and decides.
 *
 * Make it where Angular can inject, such as in a field.
 */
export class DraftAutosave {
  readonly state = signal<'none' | 'saving' | 'saved' | 'failed' | 'conflict'>('none');
  /** Why it couldn't be saved. */
  readonly problem = signal('');
  /** Something would be lost by leaving. */
  readonly unsaved = computed(() => !['none', 'saved'].includes(this.state()));

  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly author = this.auth.userId();
  private revision: string | null = null;
  /** The draft as the workspace has it, to send nothing twice. Null when that isn't known. */
  private kept: string | null = '';
  private readonly sent = new Set<string>();
  private timer?: ReturnType<typeof setTimeout>;
  private last: Promise<void> = Promise.resolve();
  private closed = false;

  /**
   * @param base The address of the title.
   * @param sendAll The version it started from is gone: from now on `read` names every file.
   */
  constructor(
    private readonly base: () => string,
    private readonly read: () => Draft | null,
    private readonly sendAll: () => void | Promise<void>
  ) {
    const document = inject(DOCUMENT);
    const hidden = () => {
      if (document.visibilityState === 'hidden' && this.timer) void this.flush();
    };
    document.addEventListener('visibilitychange', hidden);
    inject(DestroyRef).onDestroy(() => {
      this.closed = true;
      clearTimeout(this.timer);
      document.removeEventListener('visibilitychange', hidden);
    });
  }

  private get address(): string {
    return this.base() + '/draft';
  }

  /** The draft in the workspace, or null. Everything after it is a change of this one. */
  async open(): Promise<StoredDraft | null> {
    const draft = await firstValueFrom(
      this.http.get<StoredDraft | null>(this.address, inlineErrors())
    );
    this.revision = draft?.revision ?? null;
    this.kept = draft ? JSON.stringify([draft.content, draft.releaseId]) : '';
    this.state.set(draft ? 'saved' : 'none');
    this.problem.set('');
    return draft;
  }

  file(sha256: string): Promise<Blob> {
    return firstValueFrom(
      this.http.get(`${this.address}/files/${sha256}`, { ...inlineErrors(), responseType: 'blob' })
    );
  }

  changed(): void {
    if (this.state() === 'conflict') return;
    if (!this.timer && !this.unsaved() && this.text(this.read()) === this.kept) return;
    // One that failed says so until it worked.
    if (this.state() !== 'failed') this.state.set('saving');
    this.timer ??= setTimeout(() => void this.flush(), SAVE_AFTER_MS);
  }

  /** Saves now what changed. One request at a time, so that none overtakes another. */
  flush(): Promise<void> {
    clearTimeout(this.timer);
    this.timer = undefined;
    return (this.last = this.last.then(() => this.save()));
  }

  /** Saves what isn't saved yet, for somebody who wants to go: they don't wait for long. */
  leave(): Promise<void> {
    return this.state() === 'saving'
      ? Promise.race([this.flush(), new Promise<void>((done) => setTimeout(done, 5000))])
      : Promise.resolve();
  }

  /** Goes on with what is on this page, over what was saved somewhere else. */
  async keepMine(): Promise<void> {
    try {
      await this.open();
      this.kept = null;
    } catch (error) {
      return this.failed(error);
    }
    this.state.set('saving');
    await this.flush();
  }

  private text(draft: Draft | null): string {
    return draft ? JSON.stringify([draft.content, draft.releaseId]) : '';
  }

  private async save(retry = true): Promise<void> {
    if (this.closed || this.state() === 'conflict' || this.auth.userId() !== this.author) return;
    const draft = this.read();
    const text = this.text(draft);
    try {
      if (text !== this.kept) {
        // One that failed says so until it worked.
        if (this.state() !== 'failed') this.state.set('saving');
        if (draft) await this.put(draft);
        else await this.remove();
        this.kept = text;
      }
      this.problem.set('');
      // What was typed in the meantime is saved next.
      this.state.set(this.timer ? 'saving' : draft ? 'saved' : 'none');
    } catch (error) {
      if (retry && problemCode(error) === 'draft-files-missing') {
        this.sent.clear();
        await this.sendAll();
        return this.save(false);
      }
      this.failed(error);
    }
  }

  private failed(error: unknown): void {
    if (problemCode(error) === 'draft-conflict') {
      clearTimeout(this.timer);
      this.timer = undefined;
      this.state.set('conflict');
      return;
    }
    this.problem.set(errorMessage(error));
    this.state.set('failed');
    // A draft that is refused, such as one that is too large, waits for the next change.
    const { status } = error instanceof HttpErrorResponse ? error : { status: 0 };
    if (!this.closed && (status < 400 || status === 429 || status >= 500))
      this.timer ??= setTimeout(() => void this.flush(), TRY_AGAIN_AFTER_MS);
  }

  private async put({ content, releaseId, files = new Map() }: Draft): Promise<void> {
    for (const [sha256, file] of files) {
      if (this.sent.has(sha256)) continue;
      await firstValueFrom(this.http.put(`${this.address}/files/${sha256}`, file, inlineErrors()));
      this.sent.add(sha256);
    }
    const { revision } = await firstValueFrom(
      this.http.put<{ revision: string }>(
        this.address,
        { content, releaseId, revision: this.revision, files: [...files.keys()] },
        inlineErrors()
      )
    );
    this.revision = revision;
  }

  private async remove(): Promise<void> {
    if (this.revision)
      await firstValueFrom(
        this.http.delete(`${this.address}?revision=${this.revision}`, inlineErrors())
      );
    this.revision = null;
  }
}
