import { HttpClient } from '@angular/common/http';
import {
  Component,
  ElementRef,
  Injector,
  OnDestroy,
  OnInit,
  afterNextRender,
  computed,
  effect,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { HiddenNotice } from '@jagveerllc/platform/accounts';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { PageTitle } from '@jagveerllc/platform/shell';
import {
  ConfirmDialogComponent,
  LoadErrorComponent,
  trackUnsavedChanges,
} from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { StudioBuildUploadComponent, type GameUpload } from '@/features/studio/studio-build-upload';
import type { StudioGame } from '@/features/studio/studio-game';
import type { GameRelease } from '@/features/studio/studio-release-details';
import {
  END,
  StoryError,
  edit,
  insertAfter,
  move,
  newScene,
  problems,
  remove,
  write,
  type Choice,
  type EditedScene,
  type EditedStory,
} from './story';
import { StoryDrafts } from './story-drafts';
import { StoryExcerptsForm } from './story-excerpts';
import { assetPath, preparePicture, soundSeconds } from './story-files';
import {
  STORY_TOOLS,
  makeBuild,
  EXAMPLES,
  openExample,
  openStory,
  type StoryProject,
} from './story-package';
import { StorySceneForm, type PickedFile, type ScenePlace } from './story-scene';

const SAVE_AFTER_MS = 500;

/**
 * Writes a story in the page and makes a build of it: the package the Story tools make, uploaded and checked like any
 * other. The draft stays in this browser until then. Any later build can be opened here again.
 */
@Component({
  selector: 'app-story-editor',
  imports: [
    RouterLink,
    ConfirmDialogComponent,
    HiddenNotice,
    LoadErrorComponent,
    StorySceneForm,
    StoryExcerptsForm,
    StudioBuildUploadComponent,
  ],
  template: `
    <section class="page wrap-anywhere">
      <a [routerLink]="studioPage()" class="back">{{ game()?.title ?? 'Creator studio' }}</a>
      <h1 class="page-title page-title-small">Story editor</h1>
      @if (loading()) {
        <p class="mt-8 text-fg-2" role="status">Opening the story…</p>
      } @else if (loadError()) {
        <app-load-error class="mt-8" [message]="loadError()" (retry)="load()" />
      } @else if (!story()) {
        <div class="card mt-8 max-w-2xl" data-testid="story-start">
          @if (foreign()) {
            <p class="notice notice-info mb-4" role="status">
              The latest build has a reader of its own, so it can’t be opened here. A build made
              here is a new one. The others stay.
            </p>
          }
          <h2 class="section-title">Start the story</h2>
          <p class="mt-2 text-sm text-fg-2">
            Write scenes with text, pictures and sound, and let readers decide what happens. The
            language comes from the story’s details.
          </p>
          <button type="button" class="btn btn-primary mt-5 min-h-11" (click)="startEmpty()">
            Start with an empty scene
          </button>
          <div class="mt-6 flex flex-wrap items-end gap-2">
            <label class="text-sm font-medium text-fg">
              Or start from an example
              <select #example class="select mt-2 h-11">
                @for (option of examples; track option.key) {
                  <option [value]="option.key">{{ option.name }}</option>
                }
              </select>
            </label>
            <button
              type="button"
              class="btn btn-secondary min-h-11"
              [disabled]="opening()"
              (click)="startFromExample(example.value)"
            >
              Open the example
            </button>
          </div>
          @if (actionError()) {
            <p class="mt-4 text-sm text-danger-fg" role="alert">{{ actionError() }}</p>
          }
        </div>
      } @else if (story(); as current) {
        <p class="mt-2 text-sm text-fg-2" role="status" data-testid="draft-state">
          @if (saveFailed()) {
            <span class="text-warning-fg"
              >This browser can’t keep the draft. Make a build before you leave this page.</span
            >
          } @else if (!saved()) {
            Saving in this browser…
          } @else if (changed()) {
            Your draft is saved in this browser only. Make a build to keep it in your workspace.
          } @else {
            This is what the build has.
          }
        </p>
        @if (newer()) {
          <div class="notice notice-info mt-4 flex-col items-start" data-testid="newer-build">
            <p>There is a newer build than the one this draft started from.</p>
            <div class="flex flex-wrap gap-2">
              <button
                type="button"
                class="btn btn-secondary min-h-11"
                [disabled]="opening()"
                (click)="openNewer()"
              >
                Open it instead of my draft
              </button>
              <button type="button" class="btn btn-ghost min-h-11" (click)="keepDraft()">
                Keep my draft
              </button>
            </div>
          </div>
        }

        <label class="mt-6 block text-sm font-medium text-fg" for="story-title"
          >Title on the first page</label
        >
        <input
          id="story-title"
          class="input mt-2 max-w-2xl"
          maxlength="100"
          autocomplete="off"
          [value]="current.title"
          (input)="change({ title: $any($event.target).value })"
        />

        <div class="mt-6 grid items-start gap-6 lg:grid-cols-[18rem_minmax(0,1fr)]">
          <nav class="card" aria-label="Scenes">
            <h2 class="section-title">Scenes</h2>
            <ol class="mt-3 space-y-1" data-testid="scenes">
              @for (place of places(); track place.id) {
                <li>
                  <button
                    type="button"
                    class="flex min-h-11 w-full items-center gap-2 rounded-md px-3 py-2 text-left text-sm hover:bg-surface-2 aria-[current]:bg-surface-2 aria-[current]:font-semibold forced-colors:aria-[current]:outline-2"
                    [attr.aria-current]="place.id === selected() ? 'true' : null"
                    (click)="go(place.id)"
                  >
                    <span class="text-fg-3">{{ $index + 1 }}</span>&ngsp;
                    <span class="min-w-0 flex-1">{{ place.name }}</span>&ngsp;
                    @if (unfinished().has(place.id)) {
                      <span class="text-xs text-warning-fg">To do</span>
                    }
                  </button>
                </li>
              }
            </ol>
          </nav>
          @if (scene(); as open) {
            <section class="card" aria-labelledby="scene-heading">
              <h2
                #sceneHeading
                id="scene-heading"
                tabindex="-1"
                class="section-title scroll-mt-24 focus:outline-none"
              >
                Scene {{ position() + 1 }} of {{ current.scenes.length }}
              </h2>
              <div class="mt-3 mb-5 flex flex-wrap gap-2">
                <button type="button" class="btn btn-secondary min-h-11" (click)="addAfter()">
                  Add a scene after this
                </button>
                <button
                  type="button"
                  class="btn btn-ghost min-h-11"
                  [disabled]="position() === 0"
                  (click)="moveScene(-1)"
                >
                  Move up
                </button>
                <button
                  type="button"
                  class="btn btn-ghost min-h-11"
                  [disabled]="position() === current.scenes.length - 1"
                  (click)="moveScene(1)"
                >
                  Move down
                </button>
                <button
                  type="button"
                  class="btn btn-ghost min-h-11"
                  [disabled]="current.scenes.length === 1"
                  (click)="deleting.set(true)"
                >
                  Delete
                </button>
              </div>
              @if (actionError()) {
                <p class="mb-4 text-sm text-danger-fg" role="alert">{{ actionError() }}</p>
              }
              <app-story-scene
                [scene]="open"
                [places]="places()"
                [picture]="addressOf(open.image)"
                [sound]="addressOf(open.audio)"
                (changed)="changeScene(open.id, $event)"
                (picked)="addFile(open, $event)"
                (sceneWanted)="addForChoice(open, $event)"
              />
            </section>
          }
        </div>

        @if (showsExcerpts()) {
          <app-story-excerpts
            class="mt-6 block"
            [excerpts]="current.excerpts"
            [places]="places()"
            (changed)="change({ excerpts: $event })"
          />
        }

        @if (game()?.isHidden) {
          <app-hidden-notice class="mt-6">
            You can go on writing, but the story takes no new build while it is hidden.
          </app-hidden-notice>
        } @else if (!workspaces.canPublish()) {
          <p class="notice notice-info mt-6" role="status">
            This workspace cannot publish right now. You can go on writing, and make a build once
            publishing access returns.
          </p>
        }
        <div class="mt-6 grid items-start gap-6 lg:grid-cols-2">
          <section class="card" aria-labelledby="story-check-title" data-testid="story-check">
            <h2 id="story-check-title" class="section-title">Before you make a build</h2>
            @if (todo().length) {
              <ul class="mt-3 space-y-2 text-sm">
                @for (problem of todo(); track $index) {
                  <li>
                    @if (problem.scene; as id) {
                      <button type="button" class="link text-left" (click)="go(id)">
                        {{ problem.text }}
                      </button>
                    } @else {
                      {{ problem.text }}
                    }
                  </li>
                }
              </ul>
            } @else {
              <p class="mt-2 text-sm text-fg-2">
                Nothing is missing.
                @if (canBuild()) {
                  Make a build, then read it in the private preview.
                }
              </p>
            }
          </section>
          <app-studio-build-upload
            [story]="true"
            [make]="make"
            [base]="base"
            [resumeKey]="pendingUploadKey"
            [canPublish]="canBuild() && !todo().length"
            [available]="instance.publishes('story')"
            (validated)="built($event)"
          />
        </div>
        @if (release(); as id) {
          @if (justBuilt()) {
            <div class="notice notice-success mt-6 flex-col items-start" role="status">
              <p>The build is ready.</p>
              <div class="flex flex-wrap gap-2">
                @if (instance.opens('story')) {
                  <a
                    class="btn btn-primary min-h-11"
                    [routerLink]="['/stories', gameId, 'read']"
                    [queryParams]="{ preview: true, release: id, workspace: workspace?.slug }"
                    >Read the private preview</a
                  >
                }
                <a
                  class="btn btn-secondary min-h-11"
                  [routerLink]="studioPage()"
                  [queryParams]="{ release: id }"
                  fragment="releases"
                  >Go on to publishing</a
                >
              </div>
            </div>
          }
        }
        @if (deleting()) {
          <app-confirm-dialog
            title="Delete this scene?"
            [message]="
              'The text of ' +
              places()[position()].name +
              ' is gone for good, unless a build has it.'
            "
            confirmLabel="Delete the scene"
            (confirmed)="deleteScene()"
            (cancelled)="deleting.set(false)"
          />
        }
      }
    </section>
  `,
})
export class StoryEditorPage implements OnInit, OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly injector = inject(Injector);
  private readonly auth = inject(AuthService);
  private readonly pageTitle = inject(PageTitle);
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly instance = inject(Instance);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('sceneHeading');

  protected readonly workspace = this.workspaces.current();
  protected readonly gameId = inject(ActivatedRoute).snapshot.paramMap.get('gameId') ?? '';
  protected readonly base = `/api/workspaces/${encodeURIComponent(this.workspace?.id ?? '')}/games/${encodeURIComponent(this.gameId)}`;
  /** The Studio page follows an upload that this page left unfinished, and the other way around. */
  protected readonly pendingUploadKey = `ayrport.pendingUpload.${this.workspace?.id}.${this.gameId}`;
  protected readonly studioPage = computed(() =>
    this.game() ? ['/w', this.workspace?.slug, 'games', this.gameId] : ['/w', this.workspace?.slug]
  );

  protected readonly loading = signal(true);
  protected readonly loadError = signal('');
  protected readonly actionError = signal('');
  protected readonly opening = signal(false);
  protected readonly game = signal<StudioGame | null>(null);
  /** The latest build isn't one the Story tools or this page made. */
  protected readonly foreign = signal(false);
  protected readonly newer = signal<string | null>(null);

  protected readonly story = signal<EditedStory | null>(null);
  private readonly files = signal<ReadonlyMap<string, Blob>>(new Map());
  private readonly addresses = new Map<Blob, string>();
  protected readonly release = signal<string | null>(null);
  protected readonly changed = signal(false);
  protected readonly justBuilt = signal(false);
  protected readonly saved = signal(true);
  protected readonly saveFailed = signal(false);
  protected readonly deleting = signal(false);
  private saving?: ReturnType<typeof setTimeout>;
  private madeFrom: EditedStory | null = null;

  protected readonly selected = signal('');
  protected readonly position = computed(
    () => this.story()?.scenes.findIndex((scene) => scene.id === this.selected()) ?? -1
  );
  protected readonly scene = computed(() => this.story()?.scenes[this.position()]);
  protected readonly places = computed((): ScenePlace[] =>
    (this.story()?.scenes ?? []).map((scene, i) => ({
      id: scene.id,
      name: scene.title.trim() || `Scene ${i + 1}`,
    }))
  );
  protected readonly canBuild = computed(
    () => this.workspaces.canPublish() && !this.game()?.isHidden
  );
  protected readonly todo = computed(() => {
    const story = this.story();
    return story ? problems(story, new Set(this.files().keys())) : [];
  });
  protected readonly unfinished = computed(
    () => new Set(this.todo().map((problem) => problem.scene))
  );
  protected readonly examples = EXAMPLES;
  /** Explore leaves out what mature stories offer. */
  protected readonly showsExcerpts = computed(
    () => this.instance.storyExcerpts && this.game()?.suitability !== 'mature'
  );

  private readonly author = this.auth.userId() ?? '';
  private readonly drafts = new StoryDrafts(window.indexedDB, this.author, this.gameId);

  constructor() {
    trackUnsavedChanges(() => !this.saved() || this.saveFailed());
    // Someone else who signs in on this page must not see the draft.
    effect(() => {
      if ((this.auth.userId() ?? '') === this.author) return;
      this.show(null);
      this.loadError.set('Your account changed. Reopen this story from your studio.');
    });
  }

  ngOnInit(): void {
    void this.load();
  }

  ngOnDestroy(): void {
    if (!this.saved()) void this.save();
    for (const address of this.addresses.values()) URL.revokeObjectURL(address);
  }

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set('');
    try {
      const [game, releases] = await Promise.all([
        firstValueFrom(this.http.get<StudioGame>(this.base, inlineErrors())),
        firstValueFrom(this.http.get<GameRelease[]>(`${this.base}/releases`, inlineErrors())),
      ]);
      if (game.kind !== 'story') throw new StoryError('Only stories can be written here.');
      this.game.set(game);
      this.pageTitle.set(`${game.title} · Story editor`);
      const latest = releases[0]?.id ?? null;
      const kept = await this.drafts.read().catch(() => null);
      if (kept && (kept.draft.changed || kept.draft.release === latest)) {
        this.release.set(kept.draft.release);
        this.changed.set(kept.draft.changed);
        this.show(kept);
        if (latest !== kept.draft.release) this.newer.set(latest);
      } else if (latest) this.foreign.set(!(await this.openBuild(latest)));
    } catch (error) {
      this.loadError.set(this.explain(error));
    } finally {
      this.loading.set(false);
    }
  }

  /** False when the build has no story that can be edited here. */
  private async openBuild(release: string): Promise<boolean> {
    const zip = await firstValueFrom(
      this.http.get(`${this.base}/releases/${encodeURIComponent(release)}/package`, {
        ...inlineErrors(),
        responseType: 'arraybuffer',
      })
    );
    const project = openStory(new Uint8Array(zip));
    if (project) await this.start(project, release);
    return !!project;
  }

  protected startEmpty(): Promise<void> {
    const story = write({
      formatVersion: 1,
      ...this.details(),
      scenes: [newScene(END)],
      excerpts: [],
    });
    return this.start({ story, files: new Map() }, null);
  }

  protected async startFromExample(example: string): Promise<void> {
    await this.attempt(async () => {
      const project = openExample(await this.tools(), example);
      if (!project)
        throw new StoryError('The example couldn’t be opened. Start with an empty scene.');
      await this.start({ ...project, story: { ...project.story, ...this.details() } }, null);
    });
  }

  protected async openNewer(): Promise<void> {
    await this.attempt(async () => {
      if (!(await this.openBuild(this.newer()!)))
        throw new StoryError('That build has a reader of its own, so it can’t be opened here.');
      this.newer.set(null);
    });
  }

  protected keepDraft(): void {
    this.release.set(this.newer());
    this.newer.set(null);
    this.saveSoon();
  }

  /** What the story's details in the Studio decide. */
  private details() {
    const { slug, title, story } = this.game()!;
    return {
      id: slug.slice(0, 64).replace(/-$/, ''),
      title: title.slice(0, 100),
      language: story?.language ?? 'en',
    };
  }

  private async start(project: StoryProject, release: string | null): Promise<void> {
    const story = edit(project.story);
    this.release.set(release);
    this.changed.set(!release);
    this.show({ draft: { story }, files: project.files });
    this.saved.set(false);
    await this.keep(() =>
      this.drafts.replace({ story, release, changed: this.changed() }, project.files)
    );
  }

  private show(
    project: { draft: { story: EditedStory }; files: ReadonlyMap<string, Blob> } | null
  ): void {
    this.files.set(project?.files ?? new Map());
    this.story.set(project?.draft.story ?? null);
    this.selected.set(project?.draft.story.scenes[0].id ?? '');
  }

  protected change(change: Partial<EditedStory>): void {
    this.story.update((story) => story && { ...story, ...change });
    this.changed.set(true);
    this.justBuilt.set(false);
    this.saveSoon();
  }

  protected changeScene(id: string, change: Partial<EditedScene>): void {
    this.change({
      scenes: this.story()!.scenes.map((scene) =>
        scene.id === id ? { ...scene, ...change } : scene
      ),
    });
  }

  private saveSoon(): void {
    this.saved.set(false);
    clearTimeout(this.saving);
    this.saving = setTimeout(() => void this.save(), SAVE_AFTER_MS);
  }

  private save(): Promise<void> {
    clearTimeout(this.saving);
    const story = this.story();
    if (!story) return Promise.resolve();
    return this.keep(() =>
      this.drafts.write({ story, release: this.release(), changed: this.changed() })
    );
  }

  private async keep(work: () => Promise<void>): Promise<void> {
    const story = this.story();
    try {
      await work();
      this.saveFailed.set(false);
    } catch {
      this.saveFailed.set(true);
    }
    // Something typed in the meantime has its own save coming.
    if (this.story() === story) this.saved.set(true);
  }

  protected go(id: string, field?: string): void {
    this.selected.set(id);
    this.actionError.set('');
    afterNextRender(
      () => (field ? document.getElementById(field) : this.heading()?.nativeElement)?.focus(),
      { injector: this.injector }
    );
  }

  protected addAfter(): void {
    const added = insertAfter(this.story()!.scenes, this.selected());
    this.change({ scenes: added.scenes });
    this.go(added.id, 'scene-title');
  }

  protected addForChoice(from: EditedScene, choice: Choice): void {
    const added = newScene(END);
    this.change({
      scenes: [
        ...this.story()!.scenes.map((scene) =>
          scene.id === from.id
            ? {
                ...scene,
                choices: scene.choices.map((other) =>
                  other.id === choice.id ? { ...other, next: added.id } : other
                ),
              }
            : scene
        ),
        added,
      ],
    });
    this.go(added.id, 'scene-title');
  }

  protected moveScene(by: -1 | 1): void {
    this.change({ scenes: move(this.story()!.scenes, this.selected(), by) });
  }

  protected deleteScene(): void {
    const at = this.position();
    this.change({ scenes: remove(this.story()!.scenes, this.selected()) });
    this.deleting.set(false);
    this.go(this.story()!.scenes[Math.max(0, at - 1)].id);
  }

  protected async addFile(scene: EditedScene, { part, file }: PickedFile): Promise<void> {
    await this.attempt(async () => {
      const isSound = part === 'audio';
      if (isSound && !/^audio\/(mpeg|mp3)$/.test(file.type))
        throw new StoryError('Choose an MP3 file.');
      const content = isSound
        ? new Blob([file], { type: 'audio/mpeg' })
        : await preparePicture(file);
      const path = assetPath(file.name, content.type, new Set(this.files().keys()));
      this.files.update((files) => new Map(files).set(path, content));
      const seconds = isSound ? await soundSeconds(this.addressOf(path)!) : 0;
      this.changeScene(scene.id, {
        [part]: path,
        ...(seconds ? { durationSeconds: seconds } : {}),
      });
      await this.keep(() => this.drafts.addFile(path, content));
    });
  }

  /** The address of a file inside this page. */
  protected addressOf(path: string | undefined): string | undefined {
    const file = path && this.files().get(path);
    if (!file) return undefined;
    if (!this.addresses.has(file)) this.addresses.set(file, URL.createObjectURL(file));
    return this.addresses.get(file);
  }

  private async tools(): Promise<Uint8Array> {
    const zip = await firstValueFrom(
      this.http.get(`/${STORY_TOOLS}`, { ...inlineErrors(), responseType: 'arraybuffer' })
    );
    return new Uint8Array(zip);
  }

  protected readonly make = async (): Promise<File> => {
    this.madeFrom = this.story()!;
    const { language } = this.details();
    return makeBuild(
      { story: { ...write(this.madeFrom), language }, files: this.files() },
      await this.tools()
    );
  };

  protected built(upload: GameUpload): void {
    this.release.set(upload.releaseId);
    this.newer.set(null);
    this.justBuilt.set(true);
    // Changes made while it was checked are in no build yet.
    this.changed.set(this.story() !== this.madeFrom);
    void this.save();
  }

  private explain(error: unknown): string {
    return error instanceof StoryError ? error.message : errorMessage(error);
  }

  private async attempt(work: () => Promise<void>): Promise<void> {
    this.actionError.set('');
    this.opening.set(true);
    try {
      await work();
    } catch (error) {
      this.actionError.set(this.explain(error));
    } finally {
      this.opening.set(false);
    }
  }
}
