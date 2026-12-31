import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { MyProfile } from '@jagveerllc/platform/profiles';
import { trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { sha256 } from '@/shared/utils/sha256';
import { DraftAutosave, type DraftSnapshot } from '../studio/draft-autosave';
import type { StudioTitle, StudioWork, WorkRelease } from '../studio/studio-work';
import { MAX_UPLOAD, WorkUploads } from '../studio/uploads';
import { type List, parseList, printList, textIn, withMembers } from './contents';
import { DraftPreview } from './draft-preview';
import { Note } from './note';
import { Packer } from './packer';
import type { Checked, NamedFile, Opened, Packing } from './packing';
import { StudioProblem } from './problem';
import { reasonOf } from './reason';
import {
  type ArtifactProject,
  CONTENTS,
  buildInput,
  buildOf,
  isProject,
  projectHashes,
  putFile,
  textOf,
} from './project';
import { blankProject, makerOf } from './starter';

export interface Change {
  project: ArtifactProject;
  /** Files that the project names by their SHA-256 and that the title may not have yet. */
  attachments?: ReadonlyMap<string, Blob>;
}
type Comparison = Awaited<ReturnType<DraftAutosave['compare']>>;

/** Handed to the page of a title that was just made of a file or a folder (Router `info`), so that nobody opens it twice. */
export class OpenedWork {
  constructor(
    readonly work: string,
    readonly opened: Opened
  ) {}
}

/**
 * The project of one title while somebody edits it: its files, what is saved of them, how they play, and the versions made of
 * them. Never carry a file, a revision or a late answer to another title.
 */
export class ProjectSession {
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly workspaces = inject(WorkspaceService);
  private readonly auth = inject(AuthService);
  private readonly me = inject(MyProfile);
  private readonly packer = inject(Packer);
  private readonly uploads = inject(WorkUploads);
  private readonly teardown = inject(DestroyRef);

  readonly author = this.auth.userId();
  readonly workspace = this.workspaces.current();
  readonly id = this.route.snapshot.paramMap.get('workId') ?? '';
  readonly base =
    '/api/workspaces/' +
    encodeURIComponent(this.workspace?.id ?? '') +
    '/works/' +
    encodeURIComponent(this.id);
  readonly work = signal<StudioWork | null>(null);
  /** The last version was refused because this other title has its ID. */
  readonly elsewhere = signal<StudioTitle | null>(null);
  /** The files. Null while the title has versions and no draft. */
  readonly project = signal<ArtifactProject | null>(null);
  /** What the work says about itself, or null while ayr.json can't be read. */
  readonly list = computed(() => parseList(textOf(this.project(), CONTENTS) ?? ''));
  readonly comparison = signal<Comparison | null>(null);
  readonly expired = signal(false);
  /** A link of an assistant was about an earlier draft. */
  readonly staleLink = signal(false);

  /** The file that is open in the editor. */
  readonly file = signal('index.html');

  /** What is being done with the whole project. Nobody can edit it meanwhile. */
  readonly activity = signal('');
  readonly problem = signal('');
  readonly notice = signal('');
  readonly locked = computed(() => !!this.activity() || this.draft.state() === 'conflict');

  private baseVersion: string | null = null;
  private attachments = new Map<string, Blob>();
  private readonly fetched = new Map<string, Promise<Blob>>();
  private readonly newId = crypto.randomUUID();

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
    async () => {
      this.baseVersion = null;
      for (const hash of projectHashes(this.project() ?? { files: [] })) {
        const file = await this.fetched.get(hash)?.catch(() => null);
        if (file) this.attachments.set(hash, file);
      }
    }
  );
  readonly preview = new DraftPreview(this.draft, this.id);

  readonly build = computed(() => buildOf(this.project()));
  /** The source isn't what the last build was made of. */
  readonly outdated = signal(false);

  private readonly lastCheck = signal<{ project: ArtifactProject; result: Checked } | null>(null);
  readonly checking = signal(false);
  /** What the packer says about the files as they are now. Null until they are checked. */
  readonly checked = computed(() => {
    const last = this.lastCheck();
    return last && last.project === this.project() ? last.result : null;
  });
  private readonly noSecrets = new Note('no-secrets', this.id);
  /** What looks like a secret, and is none (SEC-23): the packer's marks of these texts, never the texts. */
  readonly allowed = signal<readonly string[]>(this.noSecrets.read()?.split(' ') ?? []);

  constructor() {
    trackUnsavedChanges(() => this.draft.unsaved() || !!this.activity());
    effect(() => {
      if (!this.active()) untracked(() => this.end());
    });
    effect(() => {
      const project = this.project();
      const from = this.build()?.from;
      if (!project || from === undefined) return this.outdated.set(false);
      void inputHash(project).then((hash) => {
        if (this.project() === project) this.outdated.set(hash !== from);
      });
    });
  }

  private active() {
    return (
      !!this.author &&
      !this.teardown.destroyed &&
      this.auth.userId() === this.author &&
      this.workspaces.current()?.id === this.workspace?.id &&
      this.workspaces.canEdit() &&
      this.route.snapshot.paramMap.get('workId') === this.id
    );
  }

  private end() {
    this.expired.set(true);
    this.draft.close();
    void this.preview.stop();
    this.project.set(null);
    this.work.set(null);
    this.comparison.set(null);
    this.lastCheck.set(null);
    this.attachments.clear();
    this.fetched.clear();
  }

  private ensure() {
    if (this.expired() || !this.active())
      throw new StudioProblem('This editing session ended. Reopen the title from your studio.');
  }

  /** One thing after the other, with what it is about for the status line and its problem below it. */
  async run(activity: string, action: () => Promise<void>): Promise<boolean> {
    if (this.activity() || this.expired()) return false;
    this.problem.set('');
    this.notice.set('');
    this.activity.set(activity);
    try {
      await action();
      return true;
    } catch (error) {
      this.problem.set(reasonOf(error));
      return false;
    } finally {
      this.activity.set('');
    }
  }

  readonly read = (hash: string): Promise<Blob> => {
    const attached = this.attachments.get(hash);
    if (attached) return Promise.resolve(attached);
    const known = this.fetched.get(hash);
    if (known) return known;
    const file = this.draft.file(hash);
    this.fetched.set(hash, file);
    file.catch(() => this.fetched.delete(hash));
    return file;
  };

  /** Reads the draft of this title, or starts one with what was opened or, for a title without anything, with a page. */
  async open(work: StudioWork, opened?: Opened) {
    this.ensure();
    this.work.set(work);
    const stored = await this.draft.open();
    this.ensure();
    const link = this.route.snapshot.queryParamMap;
    if (link?.has('revision') || link?.has('releaseRevision'))
      this.staleLink.set(!this.draft.matches(link.get('revision'), link.get('releaseRevision')));
    this.baseVersion = stored?.releaseId ?? null;
    this.attachments.clear();
    this.comparison.set(null);
    if (opened) return this.edit(opened);
    if (stored) return this.project.set(stored.content as ArtifactProject);
    if (work.hasVersion) return this.project.set(null);
    this.edit({
      project: blankProject(work.title, makerOf(this.workspace!, this.me.profile())),
    });
  }

  /** Reads it again, for a version or a draft that came from elsewhere. */
  reopen() {
    const work = this.work();
    return this.run('Opening', async () => {
      if (work) await this.open(work);
    });
  }

  /** A change from the page. What is wrong with it is said where it was made. */
  readonly edit = (change: Change): void => {
    this.install(change);
    this.draft.changed();
  };

  /** Writes into ayr.json. */
  write(change: (list: List) => List) {
    const project = this.project();
    const list = this.list();
    if (!project || !list) return;
    const text = printList(change(list), textOf(project, CONTENTS)!);
    this.edit({ project: putFile(project, { path: CONTENTS, text }) });
  }

  /** Adds files, each in the place of one with the same name. */
  async add(files: readonly NamedFile[]) {
    const { project, attachments } = await this.packer.run('readFiles', files);
    this.ensure();
    this.edit({
      project: project.files.reduce(putFile, this.project() ?? { files: [] }),
      attachments,
    });
  }

  private install({ project, attachments }: Change) {
    this.ensure();
    if (!isProject(project)) throw new StudioProblem('All texts together are larger than 2 MiB.');
    const held = new Set(projectHashes(project));
    this.attachments = new Map(
      [...this.attachments, ...(attachments ?? [])].filter(([hash]) => held.has(hash))
    );
    this.project.set(project);
    this.comparison.set(null);
  }

  /** Puts what an assistant proposed in the place of the draft that it read. */
  async apply(snapshot: DraftSnapshot, project: ArtifactProject) {
    this.ensure();
    if (!isProject(project)) return false;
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

  async compare() {
    const comparison = await this.draft.compare();
    this.ensure();
    this.comparison.set(comparison);
  }

  async keepMine() {
    const compared = this.comparison();
    this.ensure();
    if (!compared) return;
    await this.draft.keepMine(compared.other);
    this.comparison.set(null);
  }

  /** The saved draft, or why there is none. */
  private async saved(): Promise<DraftSnapshot> {
    const snapshot = await this.draft.flushAndSnapshot();
    this.ensure();
    if (snapshot) return snapshot;
    throw new StudioProblem(
      this.draft.state() === 'conflict'
        ? 'Somebody else changed this title. Look at the changes first.'
        : this.draft.problem() || 'The draft couldn’t be saved. Try again.'
    );
  }

  /** A file has the `id` of its work, the same in all versions. Studio writes it, because people don't make up UUIDs. */
  private identified(): ArtifactProject {
    const project = this.project();
    const list = this.list();
    if (!project) throw new StudioProblem('There are no files yet.');
    const own = textIn(list, 'id');
    const id = this.work()?.fileId || own || this.newId;
    if (!list || own === id) return project;
    const text = printList(
      // Beside the version of the format, where a person looks for it.
      Object.assign({ format: list['format'], id }, list, { id }),
      textOf(project, CONTENTS)!
    );
    return putFile(project, { path: CONTENTS, text });
  }

  private identify() {
    const project = this.identified();
    if (project !== this.project()) this.edit({ project });
  }

  private pieces(project: ArtifactProject): Promise<NamedFile[]> {
    return Promise.all(
      project.files.map(async (file) => ({
        name: file.path,
        content: 'text' in file ? file.text : await this.read(file.sha256),
      }))
    );
  }

  /** Asks the packer what is wrong with the files. An older answer never replaces that about newer files. */
  async check(): Promise<Checked | null> {
    const project = this.project();
    if (!project) return null;
    const known = this.checked();
    if (known) return known;
    this.checking.set(true);
    try {
      const pieces = await this.pieces(this.identified());
      const result = await this.packer.run('checkFiles', pieces, { allow: this.allowed() });
      if (this.project() !== project) return null;
      this.lastCheck.set({ project, result });
      return result;
    } finally {
      if (this.project() === project) this.checking.set(false);
    }
  }

  allow(finding: string) {
    this.allowed.update((all) => [...all, finding]);
    this.noSecrets.write(this.allowed().join(' '));
    this.lastCheck.set(null);
  }

  /** Takes out what these files tell about somebody beside what they show. Only their maker can want that, or not. */
  clean(paths: readonly string[]) {
    return this.run('Taking it out', async () => {
      const files = this.project()!.files.filter(({ path }) => paths.includes(path));
      const { project, attachments } = await this.packer.run(
        'cleanFiles',
        await this.pieces({ files })
      );
      this.edit({ project: project.files.reduce(putFile, this.project()!), attachments });
      this.notice.set(
        `Taken out of ${paths.length === 1 ? paths[0] : `${paths.length} files`}. Nothing else has changed.`
      );
    });
  }

  private async pack(options: Packing) {
    const packed = await this.packer.run('packFiles', await this.pieces(this.project()!), options);
    this.ensure();
    if (packed.file) return { ...packed, file: packed.file };
    const errors = packed.problems.filter(({ level }) => level === 'error');
    throw new StudioProblem(
      `It isn’t ready yet. ${errors[0]?.message ?? ''}` +
        (errors.length > 1 ? ` Check has all ${errors.length} things to fix.` : '')
    );
  }

  /** Has the source built, away from this page and without any key, and takes in what comes back. */
  async compile() {
    this.identify();
    const snapshot = await this.saved();
    const project = this.project()!;
    const from = await inputHash(project);
    const zip = await firstValueFrom(
      this.http.post(
        this.base + '/builds/compile',
        { revision: snapshot.revision, releaseRevision: snapshot.releaseRevision },
        { ...inlineErrors(), responseType: 'blob' }
      )
    ).catch((error: unknown) => {
      if (problemCode(error) === 'draft-conflict' || isConflict(error))
        this.draft.conflictAt(snapshot);
      throw error;
    });
    const change = await this.packer.run('withBuild', project, zip, from);
    if (!this.draft.isCurrent(snapshot))
      throw new StudioProblem('The files changed while it was building. Build it again.');
    this.edit(change);
    await this.saved();
  }

  /**
   * Packs the draft and has the server check it. The version that comes of it is private until somebody publishes it. A
   * version with exactly this content isn't made twice. Null when another title has the ID of the file (`elsewhere`).
   */
  async saveVersion(
    versions: readonly WorkRelease[],
    progress: (step: string) => void
  ): Promise<string | null> {
    this.elsewhere.set(null);
    this.identify();
    const snapshot = await this.saved();
    progress('Packing');
    const { file, fingerprint } = await this.pack({ allow: this.allowed() });
    const same = versions.find((version) => version.fingerprint === fingerprint);
    if (same) return same.id;
    if (file.size > MAX_UPLOAD)
      throw new StudioProblem('The packed file is larger than 256 MiB. Make its files smaller.');
    const active = () => this.active();
    const workspace = this.workspace!.id;
    const sent = await this.uploads
      .send(workspace, file, {
        work: this.id,
        draft: snapshot.revision,
        progress: (percent) => progress(`Uploading ${percent}%`),
        active,
      })
      .catch((error: unknown) => {
        if (problemCode(error) === 'draft-conflict') this.draft.conflictAt(snapshot);
        throw error;
      });
    progress('Checking');
    const done = await this.uploads.follow(workspace, sent.id, { active });
    if (done?.errorCode === 'package-other-work') {
      const id = textIn(this.list(), 'id');
      const { items } = await firstValueFrom(
        this.http.get<{ items: StudioTitle[] }>(
          `/api/workspaces/${encodeURIComponent(workspace)}/works`,
          { ...inlineErrors(), params: { q: id, limit: 1 } }
        )
      );
      this.ensure();
      this.elsewhere.set(items[0] ?? null);
      if (items.length) return null;
    }
    if (!done?.releaseId || done.status !== 'Ready')
      throw new StudioProblem(
        done?.detail ||
          'The check is taking longer than usual. Look at the versions in a few minutes.'
      );
    const id = done.releaseId;
    this.draft.acceptOwnRelease(() => (this.baseVersion = id));
    this.work.update(
      (work) => work && { ...work, hasVersion: true, fileId: textIn(this.list(), 'id') }
    );
    return id;
  }

  /** Puts the files of a version in the place of the draft. */
  async openVersion({ id }: WorkRelease) {
    const { address } = await firstValueFrom(
      this.http.post<{ address: string }>(
        `${this.base}/releases/${encodeURIComponent(id)}/downloads`,
        null,
        inlineErrors()
      )
    );
    const file = await firstValueFrom(
      this.http.get(address, { ...inlineErrors(), responseType: 'blob' })
    );
    const opened = await this.packer.run('openFile', file);
    this.ensure();
    this.baseVersion = id;
    await this.replace(opened);
  }

  /** Puts a file or a folder from the person's device in the place of the draft. */
  async import(chosen: File | readonly NamedFile[]) {
    const opened = await openFrom(this.packer, chosen, {
      title: this.work()!.title,
      maker: makerOf(this.workspace!, this.me.profile()),
    });
    this.ensure();
    await this.replace(opened);
  }

  private async replace(opened: Opened) {
    this.edit(opened);
    this.identify();
    await this.draft.replaceWithVersion();
    if (opened.leftOut.length) this.notice.set(leftOutText(opened.leftOut));
  }

  /** The draft as one `.ayr` file. Whoever gets it can read the source that is in it (SRC-6). */
  async export(withoutSource: boolean) {
    this.identify();
    const { file } = await this.pack({ allow: this.allowed(), withoutSource });
    const list = this.list();
    const name = `${textIn(list, 'title') || 'work'} ${textIn(list, 'version')}`.trim();
    const url = URL.createObjectURL(file);
    Object.assign(document.createElement('a'), {
      href: url,
      download: name.replace(/[^\p{L}\p{N} ._-]+/gu, '-') + '.ayr',
    }).click();
    setTimeout(() => URL.revokeObjectURL(url), 30_000);
  }
}

const inputHash = (project: ArtifactProject) => sha256(new Blob([buildInput(project)]));
/** The build answers with a ZIP, so the body of its error can be a Blob that nobody read. Only a changed draft is a 409 there. */
const isConflict = (error: unknown) => error instanceof HttpErrorResponse && error.status === 409;

export function openFrom(
  packer: Packer,
  chosen: File | readonly NamedFile[],
  about: { title: string; maker: string }
): Promise<Opened> {
  if (!(chosen instanceof File)) return packer.run('openFolder', chosen, about);
  if (!/\.ayr$/i.test(chosen.name))
    return Promise.reject(
      new StudioProblem('Choose an .ayr file, or a folder with the files of a work.')
    );
  return packer.run('openFile', chosen);
}

/** The files of a folder that somebody chose, with their names inside it. */
export const inFolder = (files: FileList): NamedFile[] =>
  Array.from(files, (file) => ({
    name: file.webkitRelativePath.split('/').slice(1).join('/') || file.name,
    content: file,
  }));

export const leftOutText = (names: readonly string[]) =>
  names.every((name) => name.startsWith('META-INF/'))
    ? 'Its signature was left out: it is about the file as it was.'
    : `Left out, because a work doesn’t need ${names.length === 1 ? 'it' : 'them'}: ${names.slice(0, 5).join(', ')}` +
      (names.length > 5 ? ` and ${names.length - 5} more.` : '.');
