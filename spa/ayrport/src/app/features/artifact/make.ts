import {
  Component,
  DOCUMENT,
  DestroyRef,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  linkedSignal,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { AiModelChoice } from '@jagveerllc/platform/shell';
import { ConfirmDialogComponent, Dialog } from '@jagveerllc/platform/ui';
import { Instance } from '@/core/instance';
import { Icon } from '@/shared/components/icon';
import type { StudioWork, WorkRelease } from '../studio/studio-work';
import { ArtifactFiles } from './artifact-files';
import { AskPanel } from './ask-panel';
import { about } from './asks';
import { type OpenFile, PLAN, isIdea } from './change';
import { textIn } from './contents';
import { DraftTestFrame } from './draft-test-frame';
import { ArtifactMediaJobs } from './media-jobs';
import type { NamedFile } from './packing';
import { PlanCard } from './plan-card';
import { playedFiles, textOf } from './project';
import { type ProjectSession, inFolder } from './project-session';

type View = 'ask' | 'files' | 'preview';
/** How long nobody changes anything before the preview starts again. */
const REST_MS = 1200;

/** The files of a work, and what to ask the AI model for, beside how it plays. */
@Component({
  selector: 'app-studio-make',
  imports: [
    ArtifactFiles,
    ArtifactMediaJobs,
    AskPanel,
    ConfirmDialogComponent,
    DatePipe,
    Dialog,
    DraftTestFrame,
    Icon,
    NgTemplateOutlet,
    PlanCard,
  ],
  templateUrl: './make.html',
})
export class StudioMake {
  readonly session = input.required<ProjectSession>();
  readonly work = input.required<StudioWork>();
  readonly versions = input.required<readonly WorkRelease[]>();
  /** The page shows this part. A preview that nobody sees makes no sound. */
  readonly visible = input.required<boolean>();
  /** Opens another part of the page by its id. */
  readonly go = output<string>();

  private readonly instance = inject(Instance);
  private readonly injector = inject(Injector);
  protected readonly canBuild = this.instance.managedBuilds;
  protected readonly hasAi = inject(AiModelChoice).models.length > 0;
  protected readonly hasMedia = this.instance.studioMediaEnabled;
  private readonly panel = viewChild(AskPanel);

  private readonly chosen = signal<View | null>(null);
  /** What a narrow screen shows. A wide one has the preview beside the rest. */
  protected readonly view = computed((): View => {
    const asks = this.hasAi && !!(this.idea() || this.asks().brief() || this.asks().all().length);
    return this.chosen() ?? (asks ? 'ask' : 'files');
  });
  /** What a wide screen has on its left. */
  protected readonly left = linkedSignal<View, View>({
    source: this.view,
    computation: (view, before) =>
      view === 'preview' ? (before?.value ?? (this.hasAi ? 'ask' : 'files')) : view,
  });
  protected readonly wide = signal(false);
  protected readonly phone = signal(false);
  protected readonly importing = signal(false);
  /** What went wrong in the preview that runs. */
  protected readonly broken = signal('');
  protected readonly pending = signal<File | readonly NamedFile[] | null>(null);
  protected readonly exporting = signal(false);

  protected readonly project = computed(() => this.session().project());
  protected readonly asks = computed(() => this.session().asks);
  /** There is nothing to play yet, only an idea or a plan of it. */
  protected readonly idea = computed(() => this.hasAi && isIdea(this.project()));
  protected readonly planned = computed(() => this.idea() && textOf(this.project(), PLAN) !== null);
  protected readonly about = about;
  protected readonly preview = computed(() => this.session().preview);
  /** The version that somebody would start from. */
  protected readonly newest = computed(() => this.versions()[0]);
  /** Its page is there. What still has to be built has none. */
  protected readonly playable = computed(() => {
    const entry = textIn(this.session().list(), 'entry').replace(/[?#].*$/s, '');
    return !!this.project()?.files.some(({ path }) => path === entry);
  });
  protected readonly unbuilt = computed(() => !!this.session().build() && !this.playable());
  protected readonly locked = computed(() => this.session().locked() || !!this.pending());
  protected readonly seen = computed(
    () => this.visible() && (this.wide() || this.view() === 'preview')
  );
  private started: string | null = null;

  constructor() {
    const media = inject(DOCUMENT).defaultView?.matchMedia?.('(min-width: 64rem)');
    const follow = () => this.wide.set(media?.matches ?? true);
    follow();
    media?.addEventListener('change', follow);
    inject(DestroyRef).onDestroy(() => media?.removeEventListener('change', follow));

    effect(() => {
      const asks = this.asks();
      if (this.hasAi && this.project()) untracked(() => void asks.load());
    });
    effect((cleanup) => {
      const session = this.session();
      const project = this.project();
      if (!this.seen()) {
        this.started = null;
        void untracked(() => session.preview).stop();
        return;
      }
      if (!project || this.unbuilt() || this.idea() || this.locked() || session.preview.held())
        return;
      const played = playedFiles(project);
      if (played === this.started) return;
      const timer = setTimeout(
        () => {
          this.started = played;
          void session.preview.start();
        },
        this.started === null ? 0 : REST_MS
      );
      cleanup(() => clearTimeout(timer));
    });
  }

  protected restart() {
    const project = this.project();
    this.started = project && playedFiles(project);
    void this.preview().start();
  }

  protected show(view: View) {
    this.chosen.set(view);
  }

  /** Opens the box, about these lines of a file. */
  protected ask(open: OpenFile) {
    this.asks().open.set(open);
    this.show('ask');
    afterNextRender(() => this.panel()?.focus(), { injector: this.injector });
  }

  /** What went wrong in the preview goes to the model. */
  protected repair(problem: string) {
    this.show('ask');
    void this.asks().start('Change', `This went wrong while it played. Repair it.\n${problem}`);
  }

  protected write(path: string) {
    this.session().file.set(path);
    this.show('files');
  }

  protected choose(field: HTMLInputElement, folder: boolean) {
    const { files } = field;
    if (files?.length) this.pending.set(folder ? inFolder(files) : files[0]);
    field.value = '';
    // Nothing is lost while there is only a version, which stays.
    if (!this.project()) this.replace();
  }

  protected replace() {
    const chosen = this.pending();
    const session = this.session();
    this.pending.set(null);
    if (chosen) void session.run('Opening', () => session.import(chosen));
  }

  protected openVersion(version: WorkRelease) {
    const session = this.session();
    void session.run('Opening', () => session.openVersion(version));
  }

  protected build() {
    const session = this.session();
    void session.run('Building', async () => {
      await session.compile();
      session.notice.set('It is built.');
    });
  }

  protected download() {
    if (this.project()?.files.some(({ path }) => path.startsWith('source/')))
      this.exporting.set(true);
    else this.export(false);
  }

  protected export(withoutSource: boolean) {
    const session = this.session();
    this.exporting.set(false);
    void session.run('Packing', () => session.export(withoutSource));
  }
}
