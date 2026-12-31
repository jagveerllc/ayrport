import { HttpClient } from '@angular/common/http';
import { DOCUMENT, DestroyRef, inject, signal } from '@angular/core';
import { inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { type Launch, checkLaunch } from '@/core/work/launch';
import { poll } from '@/shared/utils/poll';
import type { DraftAutosave, DraftSnapshot } from '../studio/draft-autosave';
import type { WorkUpload } from '../studio/studio-build-upload';

/** One start of the draft, which is no version yet. */
export type DraftTest = Omit<Launch, 'releaseId'> & { releaseId: null };

interface Tested {
  snapshot: DraftSnapshot;
  test: DraftTest;
}

/** Keep local changes for comparison when another editor saved after the snapshot. */
function onDraftConflict(draft: Pick<DraftAutosave, 'conflictAt'>, snapshot: DraftSnapshot) {
  return (error: unknown): never => {
    if (problemCode(error) === 'draft-conflict') draft.conflictAt(snapshot);
    throw error;
  };
}

const stale = () =>
  new Error('The draft changed or the test expired. Test again to save a version.');

/**
 * The draft that is tried, and the version that is made of exactly those files. The server packs them: it has every file
 * of the draft already. One instance per workspace, and no address of a test is kept in the browser's storage.
 */
export class ArtifactCandidate {
  private readonly http = inject(HttpClient);
  private readonly origin = inject(DOCUMENT).location.origin;
  private readonly tested = signal<Tested | null>(null);
  readonly preview = () => this.tested()?.test ?? null;
  readonly busy = signal(false);
  /** The tested files are on their way to be a version. */
  readonly saving = signal(false);
  private generation = 0;

  constructor(
    private readonly draft: Pick<
      DraftAutosave,
      'flushAndSnapshot' | 'isCurrent' | 'acceptOwnRelease' | 'conflictAt'
    >
  ) {
    inject(DestroyRef).onDestroy(() => void this.cancel());
  }

  current(): boolean {
    const tested = this.tested();
    return (
      !!tested &&
      Date.parse(tested.test.expiresAt) > Date.now() &&
      this.draft.isCurrent(tested.snapshot)
    );
  }

  async cancel(): Promise<void> {
    this.generation++;
    const tested = this.tested();
    this.tested.set(null);
    if (tested) await this.end(tested.snapshot.base, tested.test);
  }

  async start(): Promise<void> {
    if (this.busy()) throw new Error('Wait for the current test to start.');
    this.busy.set(true);
    try {
      const stopped = this.cancel();
      const generation = this.generation;
      await stopped;
      const snapshot = await this.draft.flushAndSnapshot();
      const valid = () =>
        this.generation === generation && !!snapshot && this.draft.isCurrent(snapshot);
      if (!snapshot || !valid()) throw stale();
      const { base, revision, releaseRevision } = snapshot;
      const test = await firstValueFrom(
        this.http.post<DraftTest>(base + '/builds', { revision, releaseRevision }, inlineErrors())
      ).catch(onDraftConflict(this.draft, snapshot));
      try {
        checkLaunch(test, this.origin);
        if (!valid() || !(Date.parse(test.expiresAt) > Date.now())) throw stale();
      } catch (error) {
        await this.end(base, test);
        throw error;
      }
      this.tested.set({ snapshot, test });
    } finally {
      this.busy.set(false);
    }
  }

  /** Explicit review action. A successful result is an inactive version. */
  async saveVersion(): Promise<string> {
    if (this.busy()) throw new Error('Wait for the current test to start.');
    const tested = this.tested();
    if (!tested || !this.current()) throw stale();
    const { snapshot } = tested;
    const { base, revision, releaseRevision } = snapshot;
    this.busy.set(true);
    this.saving.set(true);
    try {
      const submitted = await firstValueFrom(
        this.http.post<WorkUpload>(
          base + '/versions',
          { revision, releaseRevision: Number(releaseRevision) },
          inlineErrors()
        )
      ).catch(onDraftConflict(this.draft, snapshot));
      const uploads = base.slice(0, base.lastIndexOf('/works/')) + '/uploads/';
      const done = ({ status }: WorkUpload) => status === 'Ready' || status === 'Failed';
      const active = () => this.tested() === tested && this.draft.isCurrent(snapshot);
      const result = done(submitted)
        ? submitted
        : await poll(
            () =>
              firstValueFrom(
                this.http.get<WorkUpload>(
                  uploads + encodeURIComponent(submitted.id),
                  inlineErrors()
                )
              ),
            done,
            { deadlineMs: 10 * 60 * 1000, active }
          );
      if (!result || !active()) throw new Error('Check version history before saving another one.');
      if (result.status !== 'Ready' || !result.releaseId)
        throw new Error(result.detail || 'This version could not be saved.');
      this.draft.acceptOwnRelease();
      await this.cancel();
      return result.releaseId;
    } finally {
      this.saving.set(false);
      this.busy.set(false);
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
