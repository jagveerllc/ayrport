import { HttpClient } from '@angular/common/http';
import { DestroyRef, inject, signal } from '@angular/core';
import { inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { poll } from '@/shared/utils/poll';
import { sha256 } from '@/shared/utils/sha256';
import type { DraftAutosave, DraftSnapshot } from '../studio/draft-autosave';
import type { WorkUpload } from '../studio/studio-build-upload';
import { type ArtifactProject, isProject } from './project';

const manifest = 'ayrport-game.json';
const defaultManifest = '{"schemaVersion":3,"runtime":"web","entrypoint":"index.html"}\n';
const maxZip = 256 * 1024 * 1024;

/** Make the upload once. No project metadata, private archive wrapper or inferred dependencies. */
export async function buildStatic(
  project: ArtifactProject,
  readAsset: (hash: string) => Promise<Blob>
): Promise<File> {
  if (!isProject(project)) throw new Error('Choose a valid project to test.');
  const copy = structuredClone(project);
  const files =
    copy.recipe === 'static-v1'
      ? copy.files
      : copy.files
          .filter((f) => f.path.startsWith('dist/'))
          .map((f) => ({ ...f, path: f.path.slice(5) }));
  if (!files.some((f) => f.path === 'index.html' && 'text' in f && f.text.trim()))
    throw new Error('Add an index.html page to test this project.');
  if (files.some((f) => /^previews\/[^/]+\/index\.html$/.test(f.path) && 'text' in f && !f.text))
    throw new Error('Add content to each preview index.html before testing.');
  if (!files.some((f) => f.path === manifest))
    files.push({ path: manifest, text: defaultManifest });

  const assets = new Map<string, Uint8Array>();
  const entries: Record<string, Uint8Array> = Object.create(null);
  const encoder = new TextEncoder();
  let bytes = 0;
  for (const file of files) {
    if ('text' in file) entries[file.path] = encoder.encode(file.text);
    else {
      let data = assets.get(file.sha256);
      if (!data) {
        const blob = await readAsset(file.sha256);
        if (!blob.size || blob.size > 64 * 1024 * 1024 || (await sha256(blob)) !== file.sha256)
          throw new Error('Check the saved asset ' + file.path + ' and try again.');
        data = new Uint8Array(await blob.arrayBuffer());
        assets.set(file.sha256, data);
      }
      entries[file.path] = data;
    }
    bytes += entries[file.path].byteLength;
    if (bytes > maxZip) throw new Error('The project exceeds 256 MiB.');
  }
  const { zipSync } = await import('fflate');
  const zip = zipSync(entries, { level: 0, mtime: new Date(2000, 0, 1) });
  if (zip.length > maxZip) throw new Error('The release ZIP exceeds 256 MiB.');
  return new File([zip as BlobPart], 'artifact.zip', { type: 'application/zip' });
}

export interface ArtifactPreviewSession {
  id: string;
  embedUrl: string;
  expiresAt: string;
}

interface Candidate {
  snapshot: DraftSnapshot;
  session: ArtifactPreviewSession;
  file: File;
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

/** One instance per workspace. Neither source bytes nor launch URLs are persisted in browser storage. */
export class ArtifactCandidate {
  private readonly http = inject(HttpClient);
  private readonly active = signal<ArtifactPreviewSession | null>(null);
  readonly preview = this.active.asReadonly();
  readonly busy = signal(false);
  /** The tested files are on their way to be a version. The server ends the test once it has them. */
  readonly saving = signal(false);
  private staged?: Candidate;
  private generation = 0;

  constructor(
    private readonly draft: Pick<
      DraftAutosave,
      'flushAndSnapshot' | 'file' | 'isCurrent' | 'acceptOwnRelease' | 'conflictAt'
    >,
    private readonly project: () => ArtifactProject | null
  ) {
    inject(DestroyRef).onDestroy(() => void this.cancel());
  }

  current(): boolean {
    const session = this.active();
    const candidate = this.staged;
    return (
      !!candidate &&
      session === candidate.session &&
      Date.parse(candidate.session.expiresAt) > Date.now() &&
      this.draft.isCurrent(candidate.snapshot)
    );
  }

  private async revoke(base: string, session: ArtifactPreviewSession): Promise<void> {
    try {
      await firstValueFrom(
        this.http.delete(base + '/builds/' + encodeURIComponent(session.id), inlineErrors())
      );
    } catch {
      // A lost cancellation response cannot make a stopped preview usable again in this editor.
      // The server also enforces expiry and checks the current title and draft on every read.
    }
  }

  async cancel(): Promise<void> {
    this.generation++;
    const previous = this.staged;
    this.staged = undefined;
    this.active.set(null);
    if (previous && !this.saving()) await this.revoke(previous.snapshot.base, previous.session);
  }

  async start(): Promise<ArtifactPreviewSession> {
    if (this.busy()) throw new Error('Wait for the current build to finish.');
    this.busy.set(true);
    try {
      const stopped = this.cancel();
      const generation = this.generation;
      await stopped;
      const snapshot = await this.draft.flushAndSnapshot();
      const project = this.project();
      const valid = () =>
        this.generation === generation && !!snapshot && this.draft.isCurrent(snapshot);
      if (!snapshot || !project || !valid()) throw stale();
      const file = await buildStatic(project, (hash) => {
        if (!valid()) throw stale();
        return this.draft.file(hash);
      });
      if (!valid()) throw stale();
      const { base, revision, releaseRevision } = snapshot;
      const session = await firstValueFrom(
        this.http.post<ArtifactPreviewSession>(
          base + '/builds',
          { revision, releaseRevision },
          inlineErrors()
        )
      ).catch(onDraftConflict(this.draft, snapshot));
      if (!valid() || !(Date.parse(session.expiresAt) > Date.now())) {
        await this.revoke(base, session);
        throw stale();
      }
      const url = URL.canParse(session.embedUrl) ? new URL(session.embedUrl) : null;
      if (
        !url ||
        url.origin === location.origin ||
        url.username ||
        url.password ||
        url.search ||
        url.pathname !== '/__launch' ||
        !/^#ticket=[a-f0-9]{64}$/.test(url.hash) ||
        !/^t-[a-f0-9]{32}\./.test(url.hostname) ||
        !url.hostname.startsWith('t-' + session.id.replaceAll('-', '') + '.') ||
        !(
          url.protocol === 'https:' ||
          (url.protocol === 'http:' && url.hostname.endsWith('.localhost'))
        )
      ) {
        await this.revoke(base, session);
        throw new Error('The test needs an isolated playback address.');
      }
      this.staged = { file, snapshot, session };
      this.active.set(session);
      return session;
    } finally {
      this.busy.set(false);
    }
  }

  /** Explicit review action. A successful result is an inactive version. */
  async saveVersion(): Promise<string> {
    if (this.busy()) throw new Error('Wait for the current build to finish.');
    const candidate = this.staged;
    if (!candidate || !this.current()) throw stale();
    const { base, revision, releaseRevision } = candidate.snapshot;
    const path = base + '/uploads';
    this.busy.set(true);
    this.saving.set(true);
    try {
      const submitted = await firstValueFrom(
        this.http.post<WorkUpload>(path, candidate.file, {
          ...inlineErrors(),
          headers: {
            'Content-Type': 'application/zip',
            'Ayrport-Release-Schema': '3',
            'If-Ayrport-Build': candidate.session.id,
            'If-Ayrport-Release-Revision': releaseRevision,
            'If-Ayrport-Draft-Revision': revision,
            'Ayrport-Project-Mode': 'full',
          },
        })
      ).catch(onDraftConflict(this.draft, candidate.snapshot));
      const done = (upload: WorkUpload) => upload.status === 'Ready' || upload.status === 'Failed';
      const active = () => this.staged === candidate && this.draft.isCurrent(candidate.snapshot);
      const result = done(submitted)
        ? submitted
        : await poll(
            () =>
              firstValueFrom(
                this.http.get<WorkUpload>(
                  path + '/' + encodeURIComponent(submitted.id),
                  inlineErrors()
                )
              ),
            done,
            { deadlineMs: 10 * 60 * 1000, active }
          );
      if (!result || !active())
        throw new Error('Check version history before submitting another build.');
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
}
