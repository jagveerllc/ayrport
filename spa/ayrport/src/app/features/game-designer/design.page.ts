import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DOCUMENT,
  DestroyRef,
  computed,
  effect,
  inject,
  signal,
  type OnInit,
} from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { ConfirmDialogComponent, trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { sha256 } from '@/shared/utils/sha256';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { RemixCredit } from '../remixes/remix-credit';
import { DraftAutosave, type DraftSnapshot } from '../studio/draft-autosave';
import { DraftNoteComponent } from '../studio/draft-note';
import { StudioBuildUploadComponent, type GameUpload } from '../studio/studio-build-upload';
import type { StudioGame } from '../studio/studio-game';
import type { GameRelease } from '../studio/studio-release-details';
import { zipProblem } from '../studio/studio-start';
import { KitPlay } from './kit-play';
import { exportSource, importSource, retainedFiles, type Attachments } from './private-source';
import { kitPackage } from './kit-package';
import { EmberEditor } from './ember-editor';
import { GameAssist } from './game-assist';
import { GameletEditor, type Review } from './gamelet-editor';
import { LanternEditor } from './lantern-editor';
import {
  isProject,
  problems,
  starter,
  type GameProject,
  type Mode,
  type TestStart,
} from './project';

interface Source {
  content: unknown;
  files: string[];
  mode: Mode;
  outputSha256: string;
}
interface Replacement {
  attachments: Attachments;
  project: GameProject;
  release: string | null;
}
interface GameBuild {
  generation: number;
  snapshot: DraftSnapshot;
  mode: Mode;
}
interface HistoryEntry {
  project: GameProject;
  /** Only crossing a starter replacement restores a different base. */
  release?: string | null;
}

@Component({
  selector: 'app-design',
  imports: [
    RemixCredit,
    RouterLink,
    RegionDatePipe,
    ConfirmDialogComponent,
    DraftNoteComponent,
    StudioBuildUploadComponent,
    KitPlay,
    LanternEditor,
    EmberEditor,
    GameletEditor,
    GameAssist,
  ],
  templateUrl: './design.page.html',
})
export class DesignPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly document = inject(DOCUMENT);
  private readonly auth = inject(AuthService);
  private readonly author = this.auth.userId();
  private readonly destroyed = inject(DestroyRef);
  private readonly workspaces = inject(WorkspaceService);
  protected readonly workspace = this.workspaces.current();
  private readonly route = inject(ActivatedRoute).snapshot;
  private readonly id = this.route.paramMap.get('gameId') ?? '';
  protected readonly base = `/api/workspaces/${encodeURIComponent(this.workspace?.id ?? '')}/games/${encodeURIComponent(this.id)}`;
  protected readonly resumeKey = `ayrport.pendingUpload.${this.workspace?.id}.${this.id}`;
  protected readonly studio = ['/w', this.workspace?.slug, 'games', this.id];
  protected readonly connected = inject(Instance).opens('game');
  protected readonly game = signal<StudioGame | null>(null);
  protected readonly project = signal<GameProject | null>(null);
  protected readonly revoked = signal(false);
  protected readonly attachments = signal<Attachments>(new Set());
  protected readonly loading = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly releases = signal<GameRelease[]>([]);
  protected readonly preview = signal('');
  protected readonly replacement = signal<Replacement | null>(null);
  protected readonly playing = signal<TestStart | null>(null);
  protected readonly choosing = signal(false);
  protected readonly lowDetail = signal(false);
  protected readonly review = signal<Review>('untested');

  protected readonly back = signal<HistoryEntry[]>([]);
  protected readonly forward = signal<HistoryEntry[]>([]);
  protected readonly issues = computed(() => problems(this.project()));
  protected readonly free = computed(() => !this.game()?.paid && !this.game()?.standalonePreviews);
  protected readonly mode = computed<Mode>(() =>
    this.free() ? 'free' : this.review() === 'approved' ? 'standalone' : 'full'
  );
  protected readonly publishing = computed(
    () => this.workspaces.canPublish() && !this.game()?.isHidden
  );
  private release: string | null = null;
  private writing = false;
  private generation = 0;
  private pending: { id: string; build: GameBuild } | null = null;
  private readonly builds = new WeakMap<File, GameBuild>();
  protected readonly draft = new DraftAutosave(
    () => this.base,
    () => {
      const content = this.project();
      if (!this.writing || !content) return null;
      const files = this.attachments();
      return {
        content,
        releaseId: this.release,
        ...(files instanceof Map ? { files } : { retained: files }),
      };
    },
    () => {
      this.release = null;
    }
  );

  constructor() {
    trackUnsavedChanges(() => this.draft.unsaved());
    // Resolving a conflict can already account for a build that's still being polled.
    effect(() => {
      if (this.draft.state() === 'conflict') this.invalidateBuild();
    });
    effect(() => {
      if (!this.active()) {
        this.revoked.set(true);
        this.draft.close();
        this.clear();
        this.game.set(null);
        this.releases.set([]);
        this.preview.set('');
        this.notice.set('');
        this.error.set('Your access changed. Reopen this game in Studio.');
      }
    });
  }

  private active() {
    return (
      !this.destroyed.destroyed &&
      !this.revoked() &&
      !!this.author &&
      this.author === this.auth.userId() &&
      this.workspace?.id === this.workspaces.current()?.id &&
      (this.workspaces.status() !== 'ready' || this.workspaces.canEdit())
    );
  }

  private invalidateBuild() {
    this.generation++;
    this.pending = null;
  }

  private clear() {
    this.invalidateBuild();
    this.choosing.set(false);
    this.review.set('untested');
    this.playing.set(null);
    this.project.set(null);
    this.attachments.set(new Set());
    this.back.set([]);
    this.forward.set([]);
    this.replacement.set(null);
  }

  ngOnInit() {
    void this.open();
  }
  saveDraft() {
    return this.draft.leave();
  }

  private versions() {
    return firstValueFrom(this.http.get<GameRelease[]>(this.base + '/releases', inlineErrors()));
  }

  private async source(id: string) {
    const value = await firstValueFrom(
      this.http.get<Source>(
        this.base + '/releases/' + encodeURIComponent(id) + '/source',
        inlineErrors()
      )
    );
    if (!isProject(value.content)) throw new Error('This version needs a different kit.');
    return { ...value, content: value.content, attachments: retainedFiles(value.files) };
  }

  protected async open() {
    if (!this.active() || this.loading()) return;
    this.clear();
    this.loading.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      const [game, draft] = await Promise.all([
        firstValueFrom(this.http.get<StudioGame>(this.base, inlineErrors())),
        this.draft.open(),
      ]);
      if (!this.active()) return;
      if (game.kind !== 'game') throw new Error('Design is available for games only.');
      // Read the counter before listing versions so a concurrent release fails the next draft write.
      const releases = await this.versions();
      if (!this.active()) return;
      this.game.set(game);
      this.releases.set(releases);
      this.preview.set(releases[0]?.id ?? '');
      this.writing = !!draft;
      this.release = draft?.releaseId ?? null;
      if (draft) {
        if (!isProject(draft.content))
          throw new Error('This draft needs a different game kit. It has been kept unchanged.');
        this.attachments.set(retainedFiles(draft.files));
        this.project.set(draft.content);
        return;
      }
      if (releases.length) {
        try {
          const { content: project, attachments } = await this.source(releases[0].id);
          if (!this.active()) return;
          this.release = releases[0].id;
          this.attachments.set(attachments);
          this.project.set(project);
          return;
        } catch (error) {
          if (!(error instanceof HttpErrorResponse && error.status === 404)) throw error;
          this.notice.set(
            'The latest upload has no Studio project. Editing this starter leaves the upload intact.'
          );
        }
      }
      if (this.active()) {
        this.choosing.set(true);
        this.choose(
          this.route.queryParamMap?.get('kit') === 'ember-v1' ? 'ember-v1' : 'lantern-v1'
        );
      }
    } catch (error) {
      if (this.active()) this.error.set(this.describe(error));
    } finally {
      this.loading.set(false);
    }
  }

  protected choose(kit: GameProject['kit']) {
    if (this.choosing() && this.project()?.kit !== kit) {
      this.review.set('untested');
      this.project.set(starter(kit));
    }
  }

  protected change(next: GameProject, replaceWithStarter = false) {
    if (!this.active() || !this.project()) return;
    if (!isProject(next)) {
      this.error.set('Use whole numbers and single lines of text. This change wasn’t saved.');
      return;
    }
    this.error.set('');
    this.back.update((list) => [...list.slice(-49), this.historyEntry(replaceWithStarter)]);
    this.forward.set([]);
    this.apply(next, replaceWithStarter ? null : undefined);
  }

  private historyEntry(replacing: boolean): HistoryEntry {
    return { project: this.project()!, release: replacing ? this.release : undefined };
  }

  protected undo(redo = false) {
    const [from, to] = redo ? [this.forward, this.back] : [this.back, this.forward];
    const next = from().at(-1);
    if (!next || !this.project()) return;
    to.update((list) => [...list, this.historyEntry(next.release !== undefined)]);
    from.update((list) => list.slice(0, -1));
    this.apply(next.project, next.release);
  }

  private apply(project: GameProject, release?: string | null) {
    if (release !== undefined) {
      this.invalidateBuild();
      this.release = release;
    }
    this.choosing.set(false);
    this.review.set('untested');
    this.playing.set(null);
    this.project.set(project);
    this.writing = true;
    this.draft.changed();
  }

  protected async save() {
    this.choosing.set(false);
    this.writing = true;
    await this.draft.flush();
  }

  protected async discard() {
    this.writing = false;
    this.loading.set(true);
    await this.draft.flush();
    this.loading.set(false);
    if (this.draft.state() === 'none') await this.open();
    else this.writing = true;
  }

  protected async restore(id: string, rebuild = false) {
    if (rebuild && this.game()?.remixCredit) return;
    this.error.set('');
    try {
      const { content: project, mode, outputSha256, attachments } = await this.source(id);
      if (!this.active()) return;
      if (!rebuild) return this.replacement.set({ project, release: id, attachments });
      if (mode !== 'free' && mode !== 'full' && mode !== 'standalone')
        throw new Error('This version requires a different compiler.');
      const file = await this.zip(project, mode);
      if ((await sha256(file)) !== outputSha256)
        throw new Error(
          'The rebuilt ZIP differs from this version. Download the original ZIP in Studio.'
        );
      this.saveFile(file, 'game.zip');
    } catch (error) {
      this.error.set(
        error instanceof HttpErrorResponse && error.status === 404
          ? 'This version has no private Studio project. Choose a version built in Studio.'
          : this.describe(error)
      );
    }
  }

  protected async importSource(field: HTMLInputElement) {
    const file = field.files?.[0];
    field.value = '';
    if (!file) return;
    try {
      const source = await importSource(file);
      if (this.active()) this.replacement.set({ ...source, release: null });
    } catch {
      if (this.active())
        this.error.set(
          'Choose a Lantern v1 or Ember v1 project JSON up to 2 MiB or a private source ZIP up to 256 MiB with all its original files.'
        );
    }
  }

  protected replace({ project, release, attachments }: Replacement) {
    this.replacement.set(null);
    if (!this.active() || this.draft.state() === 'conflict') return;
    this.clear();
    this.error.set('');
    this.notice.set('');
    this.release = release;
    this.attachments.set(attachments);
    this.apply(project);
  }

  protected test(start: TestStart) {
    if (!this.active() || this.issues().length) return;
    this.playing.set(start);
    this.document.getElementById('playtest')?.scrollIntoView?.({ block: 'start' });
  }

  protected finished(won: boolean) {
    if (won && this.playing()?.challenge && !this.free() && this.review() === 'untested')
      this.review.set('tested');
  }

  protected approve(include: boolean) {
    if (this.review() !== 'untested' && (this.project()?.levels.length ?? 0) > 1)
      this.review.set(include ? 'approved' : 'tested');
  }

  private async zip(project: GameProject, mode: Mode = this.mode()) {
    const file = new File([await kitPackage(project, mode)], 'game.zip', {
      type: 'application/zip',
    });
    const problem = zipProblem(file);
    if (problem) throw new Error(problem);
    return file;
  }

  protected async download(playable = false) {
    const project = this.project();
    if (
      this.game()?.remixCredit ||
      !this.active() ||
      !project ||
      (playable && this.issues().length)
    )
      return;
    try {
      const file = playable
        ? await this.zip(project)
        : await exportSource(project, this.attachments(), (hash) => this.draft.file(hash));
      this.saveFile(file, file.name);
    } catch (error) {
      this.error.set(this.describe(error));
    }
  }

  private saveFile(file: Blob, name: string) {
    if (!this.active()) return;
    const link = this.document.createElement('a');
    link.href = URL.createObjectURL(file);
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 1000);
  }

  protected readonly make = async () => {
    if (!this.active() || this.issues().length || !this.publishing())
      throw new Error('Check the project before saving a version.');
    this.writing = true;
    this.choosing.set(false);
    const generation = this.generation;
    const mode = this.mode();
    const snapshot = await this.draft.flushAndSnapshot();
    if (!snapshot || !this.active() || generation !== this.generation)
      throw new Error('Save or reconcile the draft before building.');
    if (mode !== this.mode()) throw new Error('Gamelet settings changed. Start the build again.');
    const file = await this.zip(this.project()!, mode);
    this.builds.set(file, { generation, snapshot, mode });
    return file;
  };

  protected readonly conditions = (file: File) => {
    const build = this.builds.get(file);
    if (
      build?.generation !== this.generation ||
      build.mode !== this.mode() ||
      !this.active() ||
      !this.publishing() ||
      !this.draft.isCurrent(build.snapshot)
    )
      throw new Error('The draft changed while building. Check it and try again.');
    const { mode, snapshot } = build;
    return {
      'Ayrport-Project-Mode': mode,
      'If-Ayrport-Draft-Revision': snapshot.revision,
      'If-Ayrport-Release-Revision': snapshot.releaseRevision,
    };
  };

  protected accepted({ id, file }: { id: string; file: File }) {
    const build = this.builds.get(file);
    this.pending = build ? { id, build } : null;
  }

  protected conflict(file: File) {
    const build = this.builds.get(file);
    if (
      build?.generation === this.generation &&
      this.active() &&
      this.draft.isCurrent(build.snapshot)
    )
      this.draft.state.set('conflict');
  }

  protected async built(upload: GameUpload) {
    if (!upload.releaseId || !this.active()) return;
    const generation = this.generation;
    const build = this.pending?.id === upload.id ? this.pending.build : null;
    if (build) this.pending = null;
    // Keep later edits on this build, but leave a replacement project's base untouched.
    if (
      build?.generation === generation &&
      build.snapshot.releaseId === this.release &&
      this.writing &&
      this.draft.state() !== 'conflict'
    ) {
      this.preview.set(upload.releaseId);
      this.draft.acceptOwnRelease();
      this.release = upload.releaseId;
      await this.draft.flush();
      if (generation !== this.generation || !this.active()) return;
      if (this.draft.state() === 'conflict') this.release = build.snapshot.releaseId;
    }
    try {
      const versions = await this.versions();
      if (this.active() && generation === this.generation) {
        this.releases.set(versions);
        if (!this.preview()) this.preview.set(upload.releaseId);
      }
    } catch (error) {
      if (this.active() && generation === this.generation) this.error.set(this.describe(error));
    }
  }

  private describe(error: unknown) {
    return error instanceof Error && !(error instanceof HttpErrorResponse)
      ? error.message
      : errorMessage(error);
  }
}
