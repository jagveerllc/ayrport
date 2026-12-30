import { HttpClient, HttpErrorResponse } from '@angular/common/http';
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
  untracked,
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
import { DraftAutosave, type StoredDraft } from '@/features/studio/draft-autosave';
import { DraftNoteComponent } from '@/features/studio/draft-note';
import type { WritingEditor } from '@/features/studio/writing';
import type { StudioGame } from '@/features/studio/studio-game';
import type { GameRelease } from '@/features/studio/studio-release-details';
import {
  END,
  StoryError,
  draftFiles,
  edit,
  insertAfter,
  isEdited,
  move,
  newScene,
  problems,
  remove,
  storyFiles,
  write,
  type Choice,
  type EditedScene,
  type EditedStory,
  type Story,
} from './story';
import { verifyNarration } from './narration';
import type { NarrationFile } from './narration-editor';
import { StoryExcerptsForm } from './story-excerpts';
import { assetPath, preparePicture, sha256, soundSeconds } from './story-files';
import {
  STORY_TOOLS,
  makeBuild,
  EXAMPLES,
  openExample,
  importStory,
  typeOf,
  type ImportedStory,
  type StoryProject,
} from './story-package';
import { ArtButton } from '../studio-media/art-button';
import type { ArtPlacement } from '../studio-media/art-studio';
import { StorySceneForm, type PickedFile, type ScenePlace } from './story-scene';

const hashes = async (files: ReadonlyMap<string, Blob>): Promise<Map<string, string>> =>
  new Map(
    await Promise.all(
      [...files].map(async ([path, file]): Promise<[string, string]> => [path, await sha256(file)])
    )
  );

// Public versions contain the rendered picture and mix. Only a draft can preserve their sources.
const hasPrivateSources = (story: EditedStory) =>
  story.scenes.some((scene) => scene.narration || scene.artSources?.length);

interface StoryBuild {
  story: EditedStory;
  files: ReadonlyMap<string, Blob>;
  generation: number;
}

interface VersionChoice {
  id: string;
  project: ImportedStory;
  draft: 'replace' | 'discard' | null;
}

/**
 * Writes a story in the page and saves versions of it: the package the Story tools make, uploaded and checked like any
 * other. Until then it is the title's draft, which is kept in the workspace. Any version can be opened here again.
 */
@Component({
  selector: 'app-story-editor',
  imports: [
    RouterLink,
    ConfirmDialogComponent,
    DraftNoteComponent,
    HiddenNotice,
    LoadErrorComponent,
    StorySceneForm,
    ArtButton,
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
      } @else if (replacement(); as choice) {
        @if (choice.project.changesReader) {
          <section class="card mt-8 max-w-2xl" aria-labelledby="story-copy-title">
            <h2 class="section-title" id="story-copy-title">
              Open a copy with the standard reader?
            </h2>
            <p class="mt-2 text-fg-2">
              Studio can edit the scenes, pictures and sounds. Saving a version here will replace
              the reader and may leave out custom code or styling. The original version stays
              unchanged.
            </p>
            <p class="mt-2 text-fg-2">
              To keep the original reader, edit the project outside Studio and
              <a class="link" [routerLink]="studioPage()" fragment="upload">upload the ZIP</a>.
            </p>
            @if (choice.draft) {
              <p class="mt-4 text-warning-fg" role="alert">
                Opening the copy will discard the workspace’s unfinished changes.
              </p>
            }
            <div class="mt-5 flex flex-wrap gap-2">
              <button type="button" class="btn btn-primary min-h-11" (click)="replace(choice)">
                {{ choice.draft ? 'Replace shared draft with a copy' : 'Open a copy' }}
              </button>
              @if (choice.draft) {
                <button
                  type="button"
                  class="btn btn-secondary min-h-11"
                  (click)="keepDraft(choice)"
                >
                  Keep the draft
                </button>
              } @else {
                <a
                  class="btn btn-secondary min-h-11"
                  [routerLink]="studioPage()"
                  fragment="releases"
                >
                  Back to versions
                </a>
              }
            </div>
          </section>
        } @else {
          <app-confirm-dialog
            title="Replace the shared draft?"
            message="Opening this saved version will discard the workspace’s unfinished changes. The live version stays the same. Cancel to resume the shared draft."
            confirmLabel="Replace shared draft"
            (confirmed)="replace(choice)"
            (cancelled)="keepDraft(choice)"
          />
        }
      } @else if (!story()) {
        <div class="card mt-8 max-w-2xl" data-testid="story-start">
          @if (foreign()) {
            <p class="notice notice-info mb-4" role="status">
              The newest version has a reader of its own, so it can’t be opened here. What you write
              here becomes a new version. The others stay.
            </p>
          }
          <h2 class="section-title">Start the story</h2>
          <p class="mt-2 text-sm text-fg-2">
            Write scenes with text, pictures and sound, and let readers decide what happens. The
            language comes from the story’s details.
            @if (instance.authoring) {
              Start with an empty scene to use your idea in Ask or draft a branch by hand.
            }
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
        <app-draft-note
          class="mt-2 block"
          [same]="
            reducedCopy()
              ? 'The original version stays unchanged.'
              : release() === latest()
                ? 'This is what your newest version has.'
                : 'You are editing an earlier saved version.'
          "
          [game]="publishing() ? game() : null"
          [workspaceSlug]="workspace?.slug ?? ''"
          [draft]="draft"
          [written]="changed()"
          [saved]="!!latest()"
          [newer]="newer()"
          (other)="load(null)"
          (kept)="newer.set(false)"
          (discarded)="discard()"
        />

        @if (reducedCopy()) {
          <p class="notice notice-info mt-3" role="status">
            You are editing a copy with the standard reader. A new version may leave out custom code
            and styling. To keep the original reader,
            <a class="link" [routerLink]="studioPage()" fragment="upload">upload a ZIP</a>
            built outside Studio.
          </p>
        }
        @if (unavailable()) {
          <p class="notice notice-info mt-3" role="status">
            A saved version couldn’t be loaded. You can edit the draft. Links to its pictures and
            sounds are preserved, even when a preview is unavailable.
          </p>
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
              <app-art-button
                [base]="base"
                kind="story"
                destination="Story scene"
                (placed)="addFile(open, { part: 'image', file: $event.file }, $event)"
              />
              <app-story-scene
                [scene]="open"
                [writing]="writing"
                [places]="places()"
                [picture]="addressOf(open.image)"
                [sound]="addressOf(open.audio)"
                [base]="base"
                [files]="files()"
                (narrated)="attachNarration(open, $event)"
                (changed)="changeScene(open.id, $event)"
                (picked)="addFile(open, $event)"
                (sceneWanted)="addForChoice(open, $event)"
              />
            </section>
          }
        </div>

        @if (instance.storyExcerpts || standalonePreviews()) {
          <app-story-excerpts
            class="mt-6 block"
            [publishingEnabled]="instance.storyExcerpts"
            [excerpts]="current.excerpts"
            [places]="places()"
            [paths]="paths()"
            [paid]="standalonePreviews()"
            [story]="current"
            [files]="files()"
            (changed)="change({ excerpts: $event })"
          />
          @if (standalonePreviews() && publishing() && instance.publishes('story')) {
            <p class="mt-3 text-sm text-fg-2">
              Packaging the story outside Studio?
              <a class="link" [routerLink]="studioPage()" fragment="upload">Upload a ZIP</a>
              with a separate reader and only the approved files in each excerpt’s folder.
            </p>
          }
        }

        @if (game()?.isHidden) {
          <app-hidden-notice class="mt-6">
            You can go on writing, but the story takes no new version while it is hidden.
          </app-hidden-notice>
        } @else if (!workspaces.canPublish()) {
          <p class="notice notice-info mt-6" role="status">
            This workspace cannot publish right now. You can go on writing, and save a version once
            publishing access returns.
          </p>
        }
        <div class="mt-6 grid items-start gap-6 lg:grid-cols-2">
          <section class="card" aria-labelledby="story-check-title" data-testid="story-check">
            <h2 id="story-check-title" class="section-title">Before you save a version</h2>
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
                  Save a version, then read it in the private preview.
                }
              </p>
            }
          </section>
          @if (publishing()) {
            <app-studio-build-upload
              [story]="true"
              [make]="make"
              [base]="base"
              [resumeKey]="pendingUploadKey"
              [canPublish]="canBuild() && !todo().length"
              [available]="instance.publishes('story')"
              (accepted)="accepted($event)"
              (validated)="built($event)"
            />
          } @else {
            <button type="button" disabled class="btn btn-primary">Save version</button>
          }
        </div>
        @if (publishing() && resumed(); as id) {
          <p role="status" class="notice notice-info mt-6">
            An earlier upload finished. Your edits are still here.
            <a
              class="link"
              [routerLink]="studioPage()"
              [queryParams]="{ release: id }"
              fragment="releases"
              target="_blank"
              rel="noopener"
              >Compare this version in a new tab</a
            >
          </p>
        }
        @if (release(); as id) {
          @if (publishing() && justBuilt()) {
            <div class="notice notice-success mt-6 flex-col items-start" role="status">
              <p>Your version is saved.</p>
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
              ' is gone for good, unless a saved version has it.'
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
  private readonly route = inject(ActivatedRoute).snapshot;
  protected readonly gameId = this.route.paramMap.get('gameId') ?? '';
  private requested = this.route.queryParamMap?.get('release') ?? null;
  protected readonly replacement = signal<VersionChoice | null>(null);
  protected readonly reducedCopy = signal(false);
  private generation = 0;
  private picking = new Map<string, symbol>();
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
  /** The newest version isn't one the Story tools or this page made. */
  protected readonly foreign = signal(false);
  protected readonly latest = signal<string | null>(null);
  /** The draft started from a version that isn't the newest. */
  protected readonly newer = signal(false);

  protected readonly story = signal<EditedStory | null>(null);
  protected readonly files = signal<ReadonlyMap<string, Blob>>(new Map());
  private readonly addresses = new Map<Blob, string>();
  /** The version that it started from, or that was made of it last. */
  protected readonly standalonePreviews = computed(() => {
    const game = this.game();
    return !!(game?.paid || game?.standalonePreviews);
  });
  protected readonly release = signal<string | null>(null);
  /** The files that this version doesn't have, with their SHA-256. */
  private added = new Map<string, string>();
  /** It has something that no version has. */
  protected readonly changed = signal(false);
  protected readonly justBuilt = signal(false);
  protected readonly resumed = signal<string | null>(null);
  protected readonly deleting = signal(false);
  private readonly builds = new WeakMap<File, StoryBuild>();
  private pending: { id: string; build: StoryBuild } | null = null;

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
  protected readonly unavailable = signal(false);
  protected readonly publishing = computed(
    () => this.workspaces.canPublish() && !this.game()?.isHidden
  );
  protected readonly canBuild = computed(
    () => this.publishing() && this.draft.state() !== 'conflict' && !this.unavailable()
  );
  protected readonly paths = computed(() => {
    const story = this.story();
    return story ? (write(story).excerpts ?? []) : [];
  });
  protected readonly todo = computed(() => {
    const story = this.story();
    return story ? problems(story, this.files(), this.standalonePreviews()) : [];
  });
  protected readonly unfinished = computed(
    () => new Set(this.todo().map((problem) => problem.scene))
  );
  protected readonly examples = EXAMPLES;

  private readonly author = this.auth.userId() ?? '';
  protected readonly draft = new DraftAutosave(
    () => this.base,
    () => {
      const story = this.story();
      if (!story || !this.changed()) return null;
      const used = draftFiles(story);
      const added = [...this.added].filter(([path]) => used.has(path));
      return {
        content: { story, files: Object.fromEntries(added) },
        releaseId: this.release(),
        files: new Map(added.map(([path, hash]) => [hash, this.files().get(path)!])),
      };
    },
    async () => {
      const generation = this.generation;
      const files = this.files();
      const all = await hashes(files);
      if (generation !== this.generation || files !== this.files())
        throw new StoryError('Files changed during recovery. Save again.');
      this.added = all;
      this.release.set(null);
    }
  );

  protected readonly writing: WritingEditor = {
    releaseId: () => this.release(),
    base: () => this.base,
    draft: this.draft,
    target: () => ({
      kind: 'story',
      scene: this.scene()!,
      story: this.story()!,
      files: new Set(this.files().keys()),
    }),
    prepare: () => this.changed.set(true),
    install: (next) => {
      if (next.kind === 'story') this.change(next.story);
    },
  };

  constructor() {
    trackUnsavedChanges(() => this.draft.unsaved());
    effect(() => {
      this.story();
      this.changed();
      this.release();
      if (!this.loading() && !this.loadError() && !this.replacement())
        untracked(() => this.draft.changed());
    });
    // Someone else who signs in on this page must not see the draft.
    effect(() => {
      if (
        (this.auth.userId() ?? '') === this.author &&
        this.workspaces.current()?.id === this.workspace?.id
      )
        return;
      this.generation++;
      this.draft.close();
      this.show(null);
      this.replacement.set(null);
      this.loading.set(false);
      this.loadError.set('Your account changed. Reopen this story from your studio.');
    });
  }

  ngOnInit(): void {
    void this.load();
  }

  /** Called before the page is left. */
  saveDraft(): Promise<void> {
    return this.draft.leave();
  }

  ngOnDestroy(): void {
    this.generation++;
    for (const address of this.addresses.values()) URL.revokeObjectURL(address);
  }

  protected async load(requested = this.requested, keepDraft = false): Promise<void> {
    this.requested = requested;
    const generation = ++this.generation;
    this.loading.set(true);
    this.unavailable.set(false);
    this.loadError.set('');
    this.justBuilt.set(false);
    this.replacement.set(null);
    this.pending = null;
    try {
      // Read the precondition before listing versions. Any subsequent save will detect a race.
      const [game, draft] = await Promise.all([
        firstValueFrom(this.http.get<StudioGame>(this.base, inlineErrors())),
        this.draft.open(),
      ]);
      if (game.kind !== 'story') throw new StoryError('Only stories can be written here.');
      if (generation !== this.generation) return;
      this.game.set(game);
      this.pageTitle.set(`${game.title} · Story editor`);
      const releases = await firstValueFrom(
        this.http.get<GameRelease[]>(`${this.base}/releases`, inlineErrors())
      );
      if (generation !== this.generation) return;
      const latest = releases[0]?.id ?? null;
      this.latest.set(latest);
      this.newer.set(false);
      if (requested !== null && !this.publishing() && !draft)
        throw new StoryError(
          'Reopening a saved version is unavailable. Open the story editor from the title to write a draft.'
        );
      if (requested !== null && this.publishing()) {
        if (!releases.some((r) => r.id === requested))
          throw new StoryError(
            'This saved version is no longer available. Return to Versions to choose another.'
          );
        const project = await this.package(requested);
        if (generation !== this.generation) return;
        if (!project)
          throw new StoryError(
            'This version uses a custom reader and can’t be opened here. Your draft is unchanged.'
          );
        this.offerVersion(project, requested, draft ? 'replace' : null);
        return;
      }
      const newest = latest
        ? draft
          ? await this.draftPackage(latest)
          : await this.package(latest)
        : null;
      if (generation !== this.generation) return;
      if (!draft || !(await this.openDraft(draft, newest, generation, keepDraft))) {
        if (generation === this.generation) this.offerVersion(newest, latest, null);
      }
    } catch (error) {
      if (generation === this.generation)
        this.loadError.set(
          requested && error instanceof HttpErrorResponse && error.status === 404
            ? 'This version is no longer available. Return to Versions to choose another.'
            : this.explain(error)
        );
    } finally {
      if (generation === this.generation) this.loading.set(false);
    }
  }

  /** All routes into a saved version require consent before losing reader files. */
  private offerVersion(
    project: ImportedStory | null,
    id: string | null,
    draft: VersionChoice['draft']
  ): void {
    if (project && id && (project.changesReader || draft === 'replace')) {
      this.replacement.set({ id, project, draft });
      return;
    }
    this.openVersion(project, id, draft);
  }

  protected keepDraft(choice: VersionChoice): void {
    if (choice.draft === 'discard') this.replacement.set(null);
    else void this.load(null, true);
  }

  protected replace({ id, project, draft }: VersionChoice): void {
    this.requested = null;
    this.replacement.set(null);
    this.openVersion(project, id, draft);
  }

  /** The story in a version. Null when it has none that can be edited here. */
  private async package(release: string): Promise<ImportedStory | null> {
    const zip = await firstValueFrom(
      this.http.get(`${this.base}/releases/${encodeURIComponent(release)}/package`, {
        ...inlineErrors(),
        responseType: 'arraybuffer',
      })
    );
    return importStory(new Uint8Array(zip), () => this.tools());
  }

  /** Standalone draft text remains editable even if the original ZIP cannot be read. */
  private async draftPackage(id: string): Promise<ImportedStory | null> {
    try {
      return await this.package(id);
    } catch (error) {
      if (!(error instanceof HttpErrorResponse) || ![403, 404, 503].includes(error.status))
        throw error;
      this.unavailable.set(true);
      return null;
    }
  }

  /** False when there is nothing in the draft that the newest version doesn't have. */
  private async openDraft(
    draft: StoredDraft,
    newest: ImportedStory | null,
    generation: number,
    keepDraft: boolean
  ): Promise<boolean> {
    const { story, files: added = {} } = draft.content as {
      story?: unknown;
      files?: Record<string, string>;
    };
    if (!isEdited(story))
      throw new StoryError('This shared draft can’t be opened here. It has been kept unchanged.');
    const same =
      !keepDraft &&
      this.publishing() &&
      newest &&
      !newest.changesReader &&
      !hasPrivateSources(story) &&
      this.draft.state() !== 'conflict' &&
      this.packed(story) === JSON.stringify(newest.story);
    if (same && !storyFiles(story).size) return false;
    const first = draft.releaseId;
    // Its text stays when that version is gone, and the list of what is missing names the files.
    const base = first === this.latest() ? newest : first ? await this.draftPackage(first) : null;
    const files = new Map(base ? base.files : []);
    for (const [path, hash] of Object.entries(added)) {
      const file = await this.draft.file(hash);
      files.set(path, new Blob([file], { type: typeOf(path) }));
    }
    if (same && newest) {
      let equal = true;
      for (const path of storyFiles(story)) {
        const local = files.get(path);
        const built = newest.files.get(path);
        if (
          !local ||
          !built ||
          (local !== built && (await sha256(local)) !== (await sha256(built)))
        ) {
          equal = false;
          break;
        }
      }
      if (equal) return false;
    }
    if (generation !== this.generation) return true;
    this.added = new Map(Object.entries(added));
    // A denied download does not mean that the version was removed.
    this.release.set(first);
    this.reducedCopy.set(!!base?.changesReader);
    this.changed.set(true);
    this.show({ story, files });
    this.newer.set(first !== this.latest());
    return true;
  }

  private openVersion(
    project: ImportedStory | null,
    id: string | null,
    draft: VersionChoice['draft']
  ): void {
    this.newer.set(false);
    this.reducedCopy.set(!!project?.changesReader);
    this.foreign.set(!!id && !project);
    this.added = new Map();
    this.release.set(project && id);
    this.changed.set(false);
    this.show(project && { story: edit(project.story), files: project.files });
    if (draft === 'replace') void this.draft.replaceWithVersion();
    if (draft === 'discard') void this.draft.flush();
  }

  /** Lets go of the draft, for the newest version or a new start. */
  protected async discard(): Promise<void> {
    await this.attempt(async () => {
      const latest = this.latest();
      const current = this.story();
      const project = latest ? await this.package(latest) : null;
      if (current !== this.story())
        throw new StoryError('Your draft changed. Review it before discarding.');
      this.generation++;
      this.offerVersion(project, latest, 'discard');
    });
  }

  protected startEmpty(): Promise<void> {
    const story = write({
      formatVersion: 1,
      ...this.details(),
      scenes: [newScene(END)],
      excerpts: [],
    });
    return this.start({ story, files: new Map() });
  }

  protected async startFromExample(example: string): Promise<void> {
    await this.attempt(async () => {
      const project = openExample(await this.tools(), example);
      if (!project)
        throw new StoryError('The example couldn’t be opened. Start with an empty scene.');
      await this.start({ ...project, story: { ...project.story, ...this.details() } });
    });
  }

  /** What the story's details in the Studio decide. */
  private details() {
    const { slug, title, work } = this.game()!;
    return {
      id: slug.slice(0, 64).replace(/-$/, ''),
      title: title.slice(0, 100),
      language: work?.language ?? 'en',
    };
  }

  private async start({ story, files }: StoryProject): Promise<void> {
    this.added = await hashes(files);
    this.release.set(null);
    this.changed.set(true);
    this.show({ story: edit(story), files });
  }

  private show(project: { story: EditedStory; files: ReadonlyMap<string, Blob> } | null): void {
    this.picking.clear();
    this.files.set(project?.files ?? new Map());
    this.story.set(project?.story ?? null);
    this.selected.set(project?.story.scenes[0].id ?? '');
  }

  protected change(change: Partial<EditedStory>): void {
    this.story.update((story) => story && { ...story, ...change });
    this.changed.set(true);
    this.justBuilt.set(false);
  }

  protected changeScene(id: string, change: Partial<EditedScene>): void {
    this.change({
      scenes: this.story()!.scenes.map((scene) =>
        scene.id === id ? { ...scene, ...change } : scene
      ),
    });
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
    const story = this.story()!;
    const removed = this.selected();
    const scenes = remove(story.scenes, removed);
    const target = scenes[Math.min(at, scenes.length - 1)].id;
    const migrations = Object.fromEntries(
      Object.entries(story.migrations ?? {}).map(([id, next]) => [
        id,
        next === removed ? target : next,
      ])
    );
    this.change({ scenes, migrations: { ...migrations, [removed]: target } });
    this.deleting.set(false);
    this.go(this.story()!.scenes[Math.max(0, at - 1)].id);
  }

  protected attachNarration(
    scene: EditedScene,
    { path, file, hash, change, source }: NarrationFile
  ) {
    if (source !== scene || this.scene() !== source) return;
    this.picking.delete(scene.id + '/audio');
    this.added.set(path, hash);
    this.files.update((files) => new Map(files).set(path, file));
    this.changeScene(scene.id, change);
  }

  protected async addFile(
    scene: EditedScene,
    { part, file }: PickedFile,
    art?: Pick<ArtPlacement, 'alt' | 'sources'>
  ): Promise<void> {
    const key = [scene.id, part].join('/');
    const pick = Symbol();
    this.picking.set(key, pick);
    await this.attempt(async () => {
      const isSound = part === 'audio';
      if (isSound && !/^audio\/(mpeg|mp3)$/.test(file.type))
        throw new StoryError('Choose an MP3 file.');
      const content = isSound
        ? new Blob([file], { type: 'audio/mpeg' })
        : await preparePicture(file);
      const hash = await sha256(content);
      if (this.picking.get(key) !== pick) return;
      let seconds = 0;
      if (isSound) {
        const url = URL.createObjectURL(content);
        try {
          seconds = await soundSeconds(url);
        } finally {
          URL.revokeObjectURL(url);
        }
      }
      if (
        this.picking.get(key) !== pick ||
        !this.story()?.scenes.some((s) => s.id === scene.id && s[part] === scene[part])
      )
        return;
      const path = assetPath(file.name, content.type, new Set(this.files().keys()));
      this.added.set(path, hash);
      this.files.update((files) => new Map(files).set(path, content));
      this.changeScene(scene.id, {
        [part]: path,
        ...(art?.alt ? { description: art.alt } : {}),
        ...(isSound
          ? {
              narration: undefined,
              reviewParagraphs: !!scene.paragraphCueSeconds || !!scene.variants,
            }
          : { artSources: art?.sources.length ? art.sources : undefined }),
        ...(seconds ? { durationSeconds: seconds } : {}),
      });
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

  /** The story as a version has it. Its language is one of the details. */
  private packed(story: EditedStory): string {
    return JSON.stringify({ ...write(story), language: this.details().language });
  }

  protected readonly make = async (): Promise<File> => {
    if (!this.canBuild() || !this.instance.publishes('story'))
      throw new StoryError('Version saving is unavailable.');
    if (this.todo().length) throw new StoryError(this.todo()[0].text);
    const build = { story: this.story()!, files: this.files(), generation: this.generation };
    if (this.changed() && this.draft.tracksReleases) {
      const snapshot = await this.draft.flushAndSnapshot(this.selected());
      if (!snapshot || !this.draft.isCurrent(snapshot, this.selected()))
        throw new StoryError('Save or reconcile the draft before saving a version.');
    }
    const story = JSON.parse(this.packed(build.story)) as Story;
    if (story.scenes.some((scene) => scene.audio)) await verifyNarration(story, build.files);
    const file = await makeBuild(
      { story, files: build.files },
      await this.tools(),
      this.standalonePreviews()
    );
    if (build.generation !== this.generation || !this.canBuild())
      throw new StoryError('Reopen this story before saving.');
    this.builds.set(file, build);
    return file;
  };

  protected accepted({ id, file }: { id: string; file: File }): void {
    const build = this.builds.get(file);
    this.pending = build ? { id, build } : null;
  }

  protected async built(upload: GameUpload): Promise<void> {
    const pending = this.pending;
    // An upload resumed from session storage might be from another editor or an earlier tab.
    if (
      !upload.releaseId ||
      !pending ||
      pending.id !== upload.id ||
      pending.build.generation !== this.generation
    ) {
      this.resumed.set(upload.releaseId);
      return;
    }
    this.resumed.set(null);
    this.pending = null;
    if (!this.canBuild()) {
      this.resumed.set(upload.releaseId);
      return;
    }
    const { story, files } = pending.build;
    const previous = { release: this.release(), latest: this.latest(), added: new Map(this.added) };
    this.draft.acceptOwnRelease();
    this.latest.set(upload.releaseId);
    this.newer.set(false);
    this.justBuilt.set(false);
    const current = this.story();
    // The draft file is the link between each placed picture and the library versions it pins.
    const pinned = new Set(current?.scenes.filter((s) => s.artSources?.length).map((s) => s.image));
    let changed = current !== story || hasPrivateSources(story);
    for (const path of storyFiles(story)) {
      if (pinned.has(path)) continue;
      if (this.files().get(path) === files.get(path)) this.added.delete(path);
      else changed = true;
    }
    this.release.set(upload.releaseId);
    this.changed.set(changed);
    await this.draft.flush();
    if (pending.build.generation !== this.generation || this.pending) return;
    if (this.draft.state() === 'conflict') {
      this.release.set(previous.release);
      this.latest.set(previous.latest);
      this.added = new Map([...previous.added, ...this.added]);
      this.changed.set(true);
      this.resumed.set(upload.releaseId);
      this.actionError.set('Another save raced this version. Compare changes before continuing.');
      return;
    }
    if (this.draft.state() === 'failed') {
      this.resumed.set(upload.releaseId);
      return;
    }
    this.justBuilt.set(true);
    this.reducedCopy.set(false);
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
