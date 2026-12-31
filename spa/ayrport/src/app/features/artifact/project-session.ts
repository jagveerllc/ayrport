import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, effect, inject, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { inlineErrors } from '@jagveerllc/platform/http';
import { trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { DraftAutosave, type DraftSnapshot } from '../studio/draft-autosave';
import type { StudioGame } from '../studio/studio-game';
import type { GameRelease } from '../studio/studio-release-details';
import { ArtifactCandidate } from './candidate';
import {
  type ArtifactProject,
  isSource,
  exportSource,
  importSource,
  isProject,
  projectHashes,
} from './project';
import { attachOutput, examples } from './managed';
import { catalog } from './catalog.lock';
import { sha256 } from '@/shared/utils/sha256';
import { blankProject } from './starter';

type Change = { project: ArtifactProject; attachments?: Map<string, Blob> };
type Comparison = Awaited<ReturnType<DraftAutosave['compare']>>;
interface Source {
  content: ArtifactProject;
  outputSha256: string;
}

export function changedFiles(local: ArtifactProject, other: unknown): string[] {
  const byPath = (p: ArtifactProject) =>
    new Map(p.files.map((f) => [f.path, 'text' in f ? 'text:' + f.text : f.sha256]));
  const left = byPath(local);
  const right = isProject(other) ? byPath(other) : new Map<string, string>();
  return [...new Set([...left.keys(), ...right.keys()])]
    .filter((p) => left.get(p) !== right.get(p))
    .sort();
}

/** Holds one editor identity. Never carry a file, a revision, or an asynchronous result to another title. */
export class ProjectSession {
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly workspaces = inject(WorkspaceService);
  private readonly auth = inject(AuthService);
  readonly author = this.auth.userId();
  readonly workspace = this.workspaces.current();
  readonly id = this.route.snapshot.paramMap.get('gameId') ?? '';
  readonly base =
    '/api/workspaces/' +
    encodeURIComponent(this.workspace?.id ?? '') +
    '/games/' +
    encodeURIComponent(this.id);
  readonly manage = ['/w', this.workspace?.slug, 'games', this.id];
  readonly title = signal<StudioGame | null>(null);
  readonly project = signal<ArtifactProject | null>(null);
  readonly versions = signal<GameRelease[]>([]);
  readonly comparison = signal<Comparison | null>(null);
  readonly expired = signal(false);
  private baseVersion: string | null = null;
  private attachments = new Map<string, Blob>();
  private readonly teardown = inject(DestroyRef);

  readonly draft = new DraftAutosave(
    () => this.base,
    () => {
      const content = this.project();
      return content
        ? {
            content,
            releaseId: this.baseVersion,
            files: this.attachments,
            retained: new Set(projectHashes(content)),
          }
        : null;
    },
    () => {
      this.baseVersion = null;
    }
  );
  readonly candidate = new ArtifactCandidate(this.draft, () => this.project());
  readonly read = (hash: string) =>
    this.attachments.has(hash)
      ? Promise.resolve(this.attachments.get(hash)!)
      : this.draft.file(hash);

  constructor() {
    trackUnsavedChanges(() => this.draft.unsaved());
    effect(() => {
      if (!this.active()) {
        this.expired.set(true);
        this.draft.close();
        void this.candidate.cancel();
        this.project.set(null);
        this.title.set(null);
        this.comparison.set(null);
        this.versions.set([]);
        this.attachments.clear();
      }
    });
  }
  private active() {
    return (
      !!this.author &&
      !this.teardown.destroyed &&
      this.auth.userId() === this.author &&
      this.workspaces.current()?.id === this.workspace?.id &&
      this.workspaces.canEdit() &&
      this.route.snapshot.paramMap.get('gameId') === this.id
    );
  }
  private check() {
    if (this.expired() || !this.active()) throw new Error('Reopen this project from Studio.');
  }
  readonly staleLink = signal(false);

  async open() {
    this.check();
    const title = await firstValueFrom(this.http.get<StudioGame>(this.base, inlineErrors()));
    if (title.isHidden || title.kind !== 'game') throw new Error('This project is unavailable.');
    const stored = await this.draft.open();
    const link = this.route.snapshot.queryParamMap;
    if (link?.has('revision') || link?.has('releaseRevision'))
      this.staleLink.set(!this.draft.matches(link.get('revision'), link.get('releaseRevision')));
    this.check();
    if (stored && !isProject(stored.content))
      throw new Error('This draft cannot be opened. Download a saved version from Manage.');
    this.title.set(title);
    this.baseVersion = stored?.releaseId ?? null;
    this.attachments.clear();
    this.project.set((stored?.content as ArtifactProject) ?? blankProject());
    this.comparison.set(null);
    if (!stored) this.draft.changed();
  }

  update(change: Change) {
    if (isSource(change.project)) this.edit(change);
  }
  async example(id: string) {
    if (!examples.some((item) => item.id === id)) return;
    const bytes = await firstValueFrom(
      this.http.get('/examples/managed/' + id + '.json', {
        ...inlineErrors(),
        responseType: 'blob',
      })
    );
    if ((await sha256(bytes)) !== catalog[id])
      throw new Error('Reload Studio to get the latest example.');
    const project: unknown = JSON.parse(await bytes.text());
    if (!isProject(project) || project.starter !== id + '@1')
      throw new Error('Check the example and try again.');
    this.check();
    this.baseVersion = null;
    this.edit({ project });
    await this.draft.flush();
  }
  async compile() {
    const snapshot = await this.draft.flushAndSnapshot();
    const project = this.project();
    if (!snapshot || !project) throw new Error('Save your draft before building.');
    const zip = await firstValueFrom(
      this.http.post(
        this.base + '/builds/compile',
        { revision: snapshot.revision, releaseRevision: snapshot.releaseRevision },
        { ...inlineErrors(), responseType: 'blob' }
      )
    ).catch((error: unknown) => {
      // Compile returns a ZIP, so even its error body may be a Blob. Only a changed draft returns 409 here.
      if (error instanceof HttpErrorResponse && error.status === 409)
        this.draft.conflictAt(snapshot);
      throw error;
    });
    const change = await attachOutput(project, zip);
    if (!this.draft.isCurrent(snapshot)) throw new Error('The draft changed. Build again.');
    this.edit(change);
    await this.draft.flush();
    if (this.draft.state() !== 'saved') throw new Error('Save the updated project before testing.');
  }
  async apply(snapshot: DraftSnapshot, project: ArtifactProject) {
    this.check();
    if (!isSource(project) || !isProject(project)) return false;
    return this.draft.accept(
      snapshot,
      () => '',
      (original) => ({
        content: project,
        releaseId: original.releaseId,
        retained: new Set(projectHashes(project)),
      }),
      () => this.install({ project })
    );
  }
  private edit(change: Change) {
    this.install(change);
    this.draft.changed();
  }
  private install({ project, attachments }: Change) {
    this.check();
    if (!isProject(project)) throw new Error('Check the project paths and file sizes.');
    if (this.candidate.preview()) void this.candidate.cancel();
    const held = new Set(projectHashes(project));
    this.attachments = new Map(
      [...this.attachments, ...(attachments ?? [])].filter(([hash]) => held.has(hash))
    );
    this.project.set(project);
    this.comparison.set(null);
  }
  async compare() {
    const comparison = await this.draft.compare();
    this.check();
    this.comparison.set(comparison);
  }
  async keepMine() {
    const compared = this.comparison();
    this.check();
    if (!compared) return;
    await this.draft.keepMine(compared.other);
    this.comparison.set(null);
  }
  async history() {
    const versions = await firstValueFrom(
      this.http.get<GameRelease[]>(this.base + '/releases', inlineErrors())
    );
    this.check();
    this.versions.set(versions);
  }
  async restore(version: GameRelease) {
    const source = await firstValueFrom(
      this.http.get<Source>(
        this.base + '/releases/' + encodeURIComponent(version.id) + '/source',
        inlineErrors()
      )
    ).catch((error: unknown) => {
      if (error instanceof HttpErrorResponse && error.status === 404)
        throw new Error(
          'This version has no attached source. For an external build, use the original project files.'
        );
      throw error;
    });
    this.check();
    if (!isProject(source.content) || source.outputSha256 !== version.sha256)
      throw new Error('This version has no matching project source.');
    this.baseVersion = version.id;
    this.edit({ project: source.content });
    await this.draft.replaceWithVersion();
  }
  async import(file: File) {
    const restored = await importSource(file);
    this.check();
    this.baseVersion = null;
    this.edit(restored);
    await this.draft.flush();
  }
  async export() {
    const project = this.project();
    if (!project) return;
    const source = await exportSource(project, this.read);
    this.check();
    const url = URL.createObjectURL(source);
    const link = document.createElement('a');
    link.href = url;
    link.download = source.name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 30000);
  }
}
