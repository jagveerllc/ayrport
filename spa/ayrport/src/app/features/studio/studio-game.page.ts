import { HiddenNotice } from '@jagveerllc/platform/accounts';
import { StudioDetailsComponent } from './studio-details';
import { StudioExcerptsComponent } from './studio-excerpts';
import { Location } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import {
  DOCUMENT,
  Component,
  Directive,
  OnDestroy,
  OnInit,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { catchError, firstValueFrom, map, of, throwError } from 'rxjs';
import { AuthService } from '@jagveerllc/platform/auth';
import { BackLink, PageHistory } from '@/core/page-history';
import { Instance } from '@/core/instance';
import {
  ConfirmDialogComponent,
  TabDirective,
  TabListDirective,
  ToastService,
  trackUnsavedChanges,
} from '@jagveerllc/platform/ui';
import { PageTitle } from '@jagveerllc/platform/shell';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { RemixCredit } from '../remixes/remix-credit';
import { DiscussionComponent } from '../discussion/discussion';
import { StudioMediaEditorComponent } from './studio-media-editor';
import { StudioAchievementsComponent } from './studio-achievements';
import { StudioGameletsComponent } from './studio-gamelets';
import { StudioBoardsComponent } from './studio-boards';
import { StudioPlaysComponent } from './studio-plays';
import { StudioBuildUploadComponent, type GameUpload } from './studio-build-upload';
import { StudioSale, StudioSaleComponent } from './studio-sale';
import { StudioDeleteGameComponent } from './studio-delete-game';
import { WORDS, isNative, isOpen, sameListing, studioStatus, type StudioGame } from './studio-game';
import { StudioPeopleComponent } from './studio-people';
import { StudioRemix } from './studio-remix';
import { StudioPublicationComponent } from './studio-publication';
import { StudioReleasesComponent } from './studio-releases';
import { StudioWorkComponent } from './studio-work';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

type Part = 'work' | 'details' | 'scores' | 'gamelets' | 'excerpts' | 'statistics' | 'comments';

/** Where links to a smaller part of the page lead, by its id. */
const SECTIONS: Record<string, Part> = {
  upload: 'work',
  releases: 'work',
  description: 'details',
  audience: 'details',
  media: 'details',
  remix: 'details',
};

/** What a tab shows. It stays in the page, so what is typed in it survives a change of tab. */
@Directive({
  selector: '[appStudioPart]',
  host: {
    role: 'tabpanel',
    tabindex: '-1',
    class: 'mt-6 block scroll-mt-24 focus:outline-none',
    '[id]': 'part()',
    '[attr.aria-labelledby]': "part() + '-tab'",
    '[hidden]': 'open() !== part()',
  },
})
export class StudioPartDirective {
  readonly part = input.required<Part>({ alias: 'appStudioPart' });
  readonly open = input.required<Part>();
}

@Component({
  selector: 'app-studio-game',
  providers: [StudioSale],
  imports: [
    RemixCredit,
    ConfirmDialogComponent,
    RegionDatePipe,
    BackLink,
    RouterLink,
    DiscussionComponent,
    StudioPartDirective,
    TabDirective,
    TabListDirective,
    StudioMediaEditorComponent,
    StudioPlaysComponent,
    StudioBoardsComponent,
    StudioAchievementsComponent,
    StudioGameletsComponent,
    HiddenNotice,
    StudioDetailsComponent,
    StudioExcerptsComponent,
    StudioBuildUploadComponent,
    StudioSaleComponent,
    StudioDeleteGameComponent,
    StudioPeopleComponent,
    StudioPublicationComponent,
    StudioRemix,
    StudioReleasesComponent,
    StudioWorkComponent,
  ],
  template: `
    <section class="page wrap-anywhere">
      <a [appBack]="studioLink()" class="back">Creator studio</a>
      @if (loading()) {
        <p class="mt-12 text-fg-2">Loading…</p>
      } @else if (pageError()) {
        <div class="card mt-10">
          <h1 class="page-title page-title-small">Title unavailable</h1>
          <p class="mt-3 text-danger-fg" role="alert">{{ pageError() }}</p>
          <a [appBack]="studioLink()" class="btn btn-secondary mt-6">Back to studio</a>
        </div>
      } @else if (game(); as item) {
        <p class="eyebrow">{{ workspace()?.name }} · {{ words().name }}</p>
        <h1 class="page-title page-title-small mt-1">{{ item.title }}</h1>
        <p class="mt-2 text-sm text-fg-3" data-testid="title-status">
          {{ status() }}
        </p>
        @if (item.remixCredit; as credit) {
          <app-remix-credit [credit]="credit" />
        }
        @if (item.isHidden) {
          <app-hidden-notice class="mt-6">
            Nobody can open this {{ words().name }}, and it can’t change. If it is shown again, it
            is as you left it.
          </app-hidden-notice>
        }
        @if (releases()?.retention()?.builds; as removal) {
          <div class="card mt-8 border-warning" role="status" data-testid="retention-notice">
            <h2 class="section-title text-warning-fg">Its versions will be removed</h2>
            <p class="mt-2 text-fg-2">
              @if (removal.reason === 'hidden') {
                A moderator has hidden this {{ words().name }}.
              } @else {
                This workspace’s publishing access has ended.
              }
              Under this Ayrport’s retention policy, every version of this {{ words().name }} will
              be removed on
              <strong class="text-fg" data-testid="retention-date">{{
                removal.removeAt | regionDate: 'longDate'
              }}</strong>.
              @if (!item.remixCredit) {
                Download any version you want to keep before then.
              }
              The {{ words().name }}’s details and images stay.
            </p>
          </div>
        }
        @if (!canPublish()) {
          <div class="card mt-8">
            <p class="text-fg-2">
              This workspace cannot publish right now. Its titles stay offline until publishing
              access returns.
            </p>
            @if (workspaces.accountUrl('upgrade'); as href) {
              <a class="btn btn-primary mt-4" [href]="href">Upgrade</a>
            }
          </div>
        }
        @if (item.kind !== 'game' && !item.isHidden && (!canWrite() || !canPreview())) {
          <p class="notice notice-info mt-6" role="status">
            This Ayrport has paused {{ words().name }} {{ canWrite() ? 'previews' : 'editing' }}.
          </p>
        }
        @if (!item.isHidden) {
          <app-studio-publication
            class="mt-6 block"
            [base]="base"
            [game]="item"
            [allowed]="canChange() && canWrite()"
            [busy]="busy()"
            [unsaved]="unsaved()"
            [issue]="publishIssue()"
            [access]="details.access()"
            [listing]="details.review()"
            [save]="save"
            [releases]="releaseList"
            [editor]="editor()"
            [media]="media()"
            [canPreview]="canPreview()"
            [workspaceSlug]="workspace()?.slug ?? ''"
            [excerpts]="instance.storyExcerpts"
            (updated)="display($event)"
            (show)="show($event)"
          />
          @if (item.isPublished && item.price && canSell()) {
            <app-studio-sale class="mt-6" [item]="item" (activate)="releaseList.publish($event)" />
          }
        }

        <div appTabList class="tabs mt-10" [attr.aria-label]="'Parts of this ' + words().name">
          @for (entry of tabs(); track entry.id) {
            <button
              type="button"
              class="tab"
              [id]="entry.id + '-tab'"
              [appTab]="tab() === entry.id"
              [class.tab-active]="tab() === entry.id"
              [controls]="entry.id"
              (click)="select(entry.id)"
            >
              {{ entry.label }}
            </button>
          }
        </div>
        <div appStudioPart="work" [open]="tab()">
          @if (item.kind === 'game' && instance.projectsEnabled && canWrite()) {
            <div class="card mb-6 flex flex-wrap items-center justify-between gap-4">
              <div>
                <h2 class="section-title">Design a game</h2>
                <p class="mt-2 text-sm text-fg-2">
                  @if (item.remixCredit) {
                    Open the shared project to playtest your changes and save a version.
                  } @else {
                    Continue the shared project or start with a 2D platformer or 3D downhill course.
                    Playtest without uploading.
                  }
                </p>
              </div>
              <div class="flex flex-wrap gap-2">
                <a
                  class="btn btn-primary min-h-11"
                  [routerLink]="['/w', workspace()?.slug, 'games', item.id, 'design']"
                  >Build in Studio</a
                >
                @if (!item.isHidden && !item.remixCredit) {
                  <button type="button" class="btn btn-secondary min-h-11" (click)="show('upload')">
                    Upload build
                  </button>
                }
              </div>
            </div>
          }
          @if (isStory() && canWrite()) {
            <div class="card mb-6 flex flex-wrap items-center justify-between gap-4">
              <div>
                <h2 class="section-title">Write it here</h2>
                <p class="mt-2 text-sm text-fg-2">
                  Scenes with text, pictures, sound and choices, in your browser. It opens your
                  newest version, or starts a new story.
                </p>
              </div>
              <a
                class="btn btn-primary min-h-11"
                [routerLink]="['/w', workspace()?.slug, 'games', item.id, 'write']"
                >Open the story editor</a
              >
            </div>
          }
          <div
            class="grid items-start gap-6"
            [class]="
              native() ? 'lg:grid-cols-[minmax(0,1.6fr)_minmax(18rem,1fr)]' : 'lg:grid-cols-2'
            "
          >
            @if (native() && canWrite()) {
              <app-studio-work
                [checkSample]="!!item.paid || details.review().paid"
                [canRelease]="canChange()"
                [canDeliver]="canChange() && canPreview()"
                class="block min-w-0"
                [base]="base"
                [game]="item"
                [releases]="releaseList"
              />
            } @else if (!native() && !item.isHidden && !item.remixCredit) {
              <app-studio-build-upload
                id="upload"
                tabindex="-1"
                class="block scroll-mt-24"
                [base]="base"
                [resumeKey]="pendingUploadKey"
                [canPublish]="canChange()"
                [story]="isStory()"
                [available]="canWrite()"
                (validated)="buildValidated($event)"
              />
            }
            <app-studio-releases
              #releaseList
              id="releases"
              tabindex="-1"
              class="block min-w-0 scroll-mt-24"
              [base]="base"
              [game]="item"
              [canPublish]="canChange()"
              [canWrite]="canWrite()"
              [canPreview]="canPreview()"
              [workspaceSlug]="workspace()?.slug ?? ''"
              [linkedRelease]="linkedRelease"
              [editing]="editor()?.open() ?? null"
              [sampleIssue]="versionIssue()"
              [refreshGame]="reread"
              (edit)="openVersion($event)"
            />
          </div>
        </div>
        <div appStudioPart="details" [open]="tab()">
          @if (
            workspaces.isOwner() &&
            !item.remixCredit &&
            (item.hasRemixGrant ||
              (item.isPublished &&
                !item.isHidden &&
                !item.price &&
                !item.paid &&
                item.suitability === 'general' &&
                item.audience === 'Public' &&
                (item.kind === 'game' || item.kind === 'poem') &&
                instance.canRemix(item.kind)))
          ) {
            <app-studio-remix
              id="remix"
              tabindex="-1"
              class="scroll-mt-24"
              [base]="base"
              [game]="item"
            />
          }
          <div class="grid items-start gap-6 lg:grid-cols-2">
            <app-studio-details
              #details
              class="block"
              [base]="base"
              [game]="item"
              [team]="workspace()?.kind === 'Team'"
              [canChange]="canChange()"
              [canWrite]="canWrite()"
              [freePart]="freePart()"
              [reread]="reread"
              (saved)="display($event)"
              (submitted)="saveAll()"
            />
            <div class="space-y-6">
              @if (item.audience === 'People') {
                <app-studio-people
                  class="block"
                  [base]="base"
                  [game]="item"
                  [canEdit]="canPublish()"
                />
              }
              @if (!native()) {
                <app-studio-media-editor
                  id="media"
                  tabindex="-1"
                  class="block scroll-mt-24"
                  [base]="base"
                  [story]="isStory()"
                  [canEdit]="canChange() && canWrite()"
                  [canUpload]="canWrite()"
                  [isPublic]="isOpen(item.audience)"
                  (changed)="releases()?.refreshAll()"
                />
              }
            </div>
          </div>
          @if (workspaces.canManage() && !item.isHidden) {
            <app-studio-delete-game
              class="mt-10 block"
              [base]="base"
              [slug]="item.slug"
              [title]="item.title"
              [kind]="item.kind"
              [sold]="item.paid ?? false"
              (deleted)="gameDeleted(item)"
            />
          }
        </div>
        @if (item.kind === 'game') {
          <div appStudioPart="scores" [open]="tab()" class="space-y-6">
            <app-studio-boards
              class="block"
              [workspaceId]="workspaceId"
              [gameId]="item.id"
              [canEdit]="canChange()"
              (saved)="releases()?.refreshAll()"
            />
            <app-studio-achievements
              #achievementEditor
              class="block"
              [workspaceId]="workspaceId"
              [gameId]="item.id"
              [canEdit]="canChange()"
              (saved)="releases()?.refreshAll()"
            />
          </div>
          <div appStudioPart="gamelets" [open]="tab()">
            @if (opened().has('gamelets')) {
              <app-studio-gamelets
                [base]="base"
                [canEdit]="canChange()"
                [hasBuild]="item.hasValidatedRelease && !!item.activeReleaseId"
                [isPublic]="item.isPublished && item.audience === 'Public'"
                [achievements]="achievementEditor.savedAchievements()"
              />
            }
          </div>
        }
        <div appStudioPart="excerpts" [open]="tab()">
          @if (opened().has('excerpts')) {
            <app-studio-excerpts
              [workspace]="workspaceId"
              [workspaceSlug]="workspace()?.slug ?? ''"
              [storyId]="item.id"
              [release]="item.activeReleaseId"
              [parentToken]="item.stateToken"
              [isPublic]="item.audience === 'Public' && item.isPublished && !item.isHidden"
              [canEdit]="canChange()"
              [mature]="item.suitability === 'mature'"
            />
          }
        </div>
        <div appStudioPart="statistics" [open]="tab()">
          @if (opened().has('statistics')) {
            <app-studio-plays [workspaceId]="workspaceId" [item]="item" [seller]="canSell()" />
          }
        </div>
        <div appStudioPart="comments" [open]="tab()" class="card">
          @if (opened().has('comments')) {
            <app-discussion
              [gameId]="item.id"
              [gameTitle]="item.title"
              [story]="isStory()"
              [management]="true"
            />
          }
        </div>
        @if (unsaved() || busy()) {
          <div class="save-bar" data-testid="save-bar">
            <p class="min-w-0 flex-1 text-sm" role="status">{{ saveNote() }}</p>
            @if (canGoLive()) {
              <button
                type="button"
                class="btn btn-primary min-h-11"
                [disabled]="busy() || !!saveIssue() || !!draftIssue()"
                (click)="saveAll(true)"
              >
                Save and publish
              </button>
            }
            @if (splitSave()) {
              <button
                type="button"
                class="btn btn-secondary min-h-11"
                [disabled]="busy() || !canChange() || !!details.issue()"
                (click)="saveListing()"
              >
                {{ item.isPublished ? 'Update live listing' : 'Save details' }}
              </button>
            }
            <!-- It belongs to the form of the details, so that Enter saves there too. -->
            <button
              type="submit"
              form="details-form"
              class="btn min-h-11"
              [class]="canGoLive() ? 'btn-secondary' : 'btn-primary'"
              [disabled]="
                busy() || !!(splitSave() ? editor()?.issue() : saveIssue()) || !canChange()
              "
            >
              {{
                editor()?.hasEdits()
                  ? 'Save version'
                  : item.isPublished && native()
                    ? 'Update live listing'
                    : 'Save'
              }}
            </button>
          </div>
        }
        @if (replacing(); as release) {
          <app-confirm-dialog
            title="Open this version?"
            message="It takes the place of what is in the editor. What you changed there and didn’t save is lost."
            confirmLabel="Open it"
            (confirmed)="openVersion(release, true)"
            (cancelled)="replacing.set(null)"
          />
        }
      }
    </section>
  `,
  styles: `
    .save-bar {
      position: sticky;
      bottom: var(--below);
      z-index: 20;
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.75rem;
      margin-top: 1.5rem;
      padding: 0.75rem 1.25rem;
      border: 1px solid var(--color-line-strong);
      border-radius: 1rem;
      background: var(--color-surface);
    }
  `,
})
export class StudioGamePage implements OnInit, OnDestroy {
  private readonly achievements = viewChild(StudioAchievementsComponent);
  private readonly gamelets = viewChild(StudioGameletsComponent);
  private readonly boards = viewChild(StudioBoardsComponent);
  protected readonly media = viewChild(StudioMediaEditorComponent);
  private readonly work = viewChild(StudioWorkComponent);
  protected readonly editor = computed(() => (this.work()?.ready() ? this.work() : undefined));
  private readonly buildUpload = viewChild(StudioBuildUploadComponent);
  private readonly details = viewChild(StudioDetailsComponent);
  private readonly people = viewChild(StudioPeopleComponent);
  protected readonly releases = viewChild(StudioReleasesComponent);
  private readonly publication = viewChild(StudioPublicationComponent);

  protected readonly hasEdits = (): boolean => {
    if (!this.game()) return false;
    return !!(
      this.details()?.hasEdits() ||
      this.people()?.hasEdits() ||
      this.achievements()?.hasEdits() ||
      this.gamelets()?.hasEdits() ||
      this.boards()?.hasEdits() ||
      this.media()?.hasEdits() ||
      // What is written is kept as a draft, so leaving loses it only while it isn’t.
      this.editor()?.unsaved() ||
      this.buildUpload()?.hasEdits() ||
      this.releases()?.hasEdits()
    );
  };

  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly injector = inject(Injector);
  protected readonly linkedRelease = this.route.snapshot.queryParamMap?.get('release') || null;
  private readonly router = inject(Router);
  private readonly history = inject(PageHistory);
  private readonly location = inject(Location);
  private readonly document = inject(DOCUMENT);
  private readonly toast = inject(ToastService);
  private readonly pageTitle = inject(PageTitle);
  protected readonly auth = inject(AuthService);
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly instance = inject(Instance);
  protected readonly isStory = computed(() => this.game()?.kind === 'story');
  protected readonly isOpen = isOpen;
  private readonly kind = computed(() => this.game()?.kind ?? 'game');
  protected readonly words = computed(() => WORDS[this.kind()]);
  /** A poem, graphic or track, which is made on this page. */
  protected readonly native = computed(() => isNative(this.kind()));
  /** This Ayrport takes new versions of it. */
  protected readonly canWrite = computed(() => this.instance.publishes(this.kind()));
  protected readonly canPreview = computed(
    () => this.instance.opens(this.kind()) && !this.game()?.isHidden
  );
  /** The route's workspace, made current by the `/w/:slug` guard. */
  protected readonly workspace = this.workspaces.current;
  protected readonly canPublish = this.workspaces.canPublish;
  protected readonly canChange = computed(() => this.canPublish() && !this.game()?.isHidden);
  /** The Studio, with the search that this title was found by. */
  protected readonly studioLink = computed(() => {
    const path = this.workspace() ? `/w/${this.workspace()!.slug}` : '/studio';
    return this.history.openedFrom(path) ?? path;
  });
  protected readonly workspaceId = this.workspace()?.id ?? '';
  private readonly gameId = this.route.snapshot.paramMap.get('gameId') ?? '';
  protected readonly base = `/api/workspaces/${encodeURIComponent(this.workspaceId)}/games/${encodeURIComponent(this.gameId)}`;
  protected readonly pendingUploadKey = `ayrport.pendingUpload.${this.workspaceId}.${this.gameId}`;
  protected readonly game = signal<StudioGame | null>(null);
  protected readonly canSell = computed(
    () =>
      !!this.game()?.creatorSales &&
      !this.game()?.remixCredit &&
      !this.game()?.isHidden &&
      this.workspaces.isOwner()
  );
  protected readonly status = computed(
    () => studioStatus({ ...this.game()!, canReturn: false }).name
  );
  private readonly sale = inject(StudioSale);
  private readonly saving = signal(false);
  protected readonly busy = computed(
    () =>
      this.saving() ||
      !!this.details()?.saving() ||
      !!this.editor()?.busy() ||
      !!this.publication()?.publishing()
  );
  /** A version that somebody wants in the editor, which has changes that aren't saved. */
  protected readonly replacing = signal<string | null>(null);
  /** What the free part of it misses before it can be sold: in the editor, or in its version. */
  protected readonly freePart = computed(
    () => this.work()?.publicationSample().issue ?? this.sale.offer()?.sampleIssue ?? ''
  );
  /** Switching versions leaves unsaved edits in place. Save and publish uses those edits. */
  protected readonly versionIssue = computed(() =>
    this.game()?.paid && this.native() ? this.freePart() : ''
  );
  protected readonly draftIssue = computed(() =>
    this.game()?.paid ? (this.editor()?.draftSample().issue ?? '') : ''
  );
  protected readonly tabs = computed((): { id: Part; label: string }[] => {
    const game = this.game();
    if (!game) return [];
    const open = game.isPublished && isOpen(game.audience) && !game.isHidden;
    const { name } = this.words();
    const statistics = { id: 'statistics' as const, label: 'Statistics' };
    return [
      { id: 'work', label: name[0].toUpperCase() + name.slice(1) },
      { id: 'details', label: 'Details' },
      ...(this.isStory() && this.instance.storyExcerpts
        ? [{ id: 'excerpts' as const, label: 'Excerpts' }]
        : []),
      ...(game.kind === 'game'
        ? [
            { id: 'scores' as const, label: 'Scores' },
            { id: 'gamelets' as const, label: 'Gamelets' },
          ]
        : []),
      ...(game.isPublished || game.activeReleaseId ? [statistics] : []),
      ...(open && !this.native() ? [{ id: 'comments' as const, label: 'Comments' }] : []),
    ];
  });
  /** The tabs opened so far, the current one last. The rest load nothing yet. */
  protected readonly opened = signal<ReadonlySet<Part>>(new Set());
  protected readonly tab = computed((): Part => {
    const current = [...this.opened()].at(-1);
    return this.tabs().find((tab) => tab.id === current)?.id ?? 'details';
  });
  protected readonly loading = signal(true);
  protected readonly pageError = signal('');
  private destroyed = false;
  private gameRead = 0;

  constructor() {
    trackUnsavedChanges(() => this.hasEdits());
    // A signed-out editor's draft must never reappear for a later account in the same workspace.
    const author = this.auth.userId();
    effect(() => {
      if (
        this.auth.userId() !== author ||
        (this.workspaces.status() === 'ready' &&
          (this.workspace()?.id !== this.workspaceId || !this.workspaces.canEdit()))
      ) {
        this.destroyed = true;
        untracked(() => this.work()?.draft.close());
        this.game.set(null);
        this.pageError.set('Your access changed. Reopen this title from your studio.');
      }
    });
    effect(() => {
      const game = this.game();
      if (game && this.canSell()) untracked(() => this.sale.load(game.id));
    });
  }

  ngOnInit(): void {
    void this.load();
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  /** Called before the page is left. */
  async saveDraft(): Promise<void> {
    await this.editor()?.draft.leave();
  }

  private async load(): Promise<void> {
    if (!this.workspaceId || !this.gameId) {
      this.pageError.set('This link is invalid.');
      this.loading.set(false);
      return;
    }
    if (!this.workspaces.canEdit()) {
      this.pageError.set('You do not have access to this creator workspace.');
      this.loading.set(false);
      return;
    }
    try {
      const game = await this.readGame();
      if (!game) return;
      if (!this.instance.kinds.includes(game.kind)) {
        this.pageError.set('This medium is unavailable on this Ayrport.');
        return;
      }
      this.display(game);
      this.open(game.hasValidatedRelease && !isNative(game.kind) ? 'details' : 'work');
      // The router scrolled before the game was here.
      if (this.route.snapshot.fragment) this.show(this.route.snapshot.fragment);
    } catch (error) {
      this.pageError.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  private open(part: Part): void {
    this.opened.update((parts) => new Set([...parts].filter((p) => p !== part).concat(part)));
  }

  protected select(part: Part): void {
    this.open(part);
    this.location.replaceState(
      this.router.url.split('#')[0] + '#' + part,
      '',
      this.location.getState()
    );
  }

  /** Opens a tab, or the one with this part of the page, and goes there. */
  protected show(id: string): void {
    const part = this.tabs().find((tab) => tab.id === id)?.id ?? SECTIONS[id];
    if (!part) return;
    this.open(part);
    afterNextRender(
      () => {
        const target = this.document.getElementById(id);
        target?.focus({ preventScroll: true });
        target?.scrollIntoView?.({ block: 'start' });
      },
      { injector: this.injector }
    );
  }

  // Ignore a slow read (including a failure) after a newer read or a successful write.
  private readGame(): Promise<StudioGame | null> {
    const request = ++this.gameRead;
    const current = () => !this.destroyed && request === this.gameRead;
    return firstValueFrom(
      this.http.get<StudioGame>(this.base, inlineErrors()).pipe(
        map((game) => (current() ? game : null)),
        catchError((error) => (current() ? throwError(() => error) : of(null)))
      )
    );
  }

  /** Shows the title as an answer has it. The details keep what somebody is typing. */
  protected display(game: StudioGame): void {
    if (this.destroyed || game === this.game()) return;
    this.gameRead++;
    this.game.set(game);
    this.pageTitle.set(`${game.title} · Studio`);
  }

  /** Something that the button at the bottom saves has changed. */
  protected unsaved(): boolean {
    return !!this.details()?.hasEdits() || !!this.editor()?.hasEdits();
  }
  protected saveIssue(): string {
    const [details, editor] = [this.details(), this.editor()];
    return (details?.hasEdits() && details.issue()) || (editor?.hasEdits() && editor.issue()) || '';
  }
  /** Why it can't be published as the page has it. */
  protected publishIssue(): string {
    if (this.game()?.isPublished) return this.versionIssue();
    const editor = this.editor();
    const unwritten = editor && (editor.hasEdits() || !this.game()?.hasValidatedRelease);
    return (unwritten && editor.issue()) || (this.details()?.publishIssue() ?? '');
  }
  protected splitSave(): boolean {
    return !!this.editor()?.hasEdits() && !!this.details()?.hasEdits();
  }

  protected async saveListing(): Promise<void> {
    if (this.busy() || !this.details()?.hasEdits()) return;
    this.saving.set(true);
    try {
      if (await this.details()?.save())
        this.toast.success('Details saved. Your draft stays in the editor.');
    } finally {
      this.saving.set(false);
    }
  }

  /** The new version can go live with the same click. */
  protected canGoLive(): boolean {
    return (
      !this.splitSave() &&
      !!this.game()?.isPublished &&
      !!this.editor()?.hasEdits() &&
      !this.releases()?.awaitsReview('new')
    );
  }
  protected saveNote(): string {
    if (!this.canChange())
      return 'You can edit your private draft. Version saves and publication are paused.';
    if (this.busy()) return this.editor()?.busy() || 'Saving…';
    if (this.splitSave())
      return this.game()?.isPublished
        ? 'Saving a version leaves the listing alone. Updating the listing takes effect immediately.'
        : 'Save your version and your listing details separately.';
    const { people } = this.words();
    return (
      this.saveIssue() ||
      (this.canGoLive() && this.draftIssue()) ||
      (!this.game()?.isPublished
        ? this.details()?.hasEdits()
          ? 'You have changes that aren’t saved.'
          : 'Save makes a version of your draft.'
        : this.editor()?.hasEdits()
          ? `${people} keep the live version until you publish this one.`
          : 'What you save is live at once.')
    );
  }

  /** Saves the details and what is in the editor. Null when something wasn't saved. */
  protected readonly save = async (publishing = true): Promise<StudioGame | null> => {
    const [details, editor, releases] = [this.details()!, this.editor(), this.releases()!];
    const version = editor?.version();
    let reviewed = this.game()!;
    let selected = releases.selectedId();
    // A new draft has no audience yet. The form offers one.
    const opens = publishing && reviewed.audience === 'Private';
    // Saving a version never sends pending listing edits. Explicit publication still validates both.
    if ((publishing || !version?.edited) && (details.hasEdits() || opens)) {
      const saved = await details.save();
      if (!saved) return null;
      if (
        publishing &&
        (version !== this.editor()?.version() || selected !== releases.selectedId())
      )
        return releases.conflict();
      reviewed = saved;
    }
    if (editor && version?.edited) {
      selected = await editor.save();
      if (!selected || !(await releases.refreshAll(selected))) return null;
      const current = this.game();
      if (!current) return null;
      // A new edition can become active on an offline title. It never switches a live one.
      if (
        publishing &&
        (this.editor()?.version().work !== version.work ||
          editor.open() !== selected ||
          !sameListing(reviewed, current) ||
          current.liveMetadataRevision !== reviewed.liveMetadataRevision ||
          (current.activeReleaseId !== reviewed.activeReleaseId &&
            (reviewed.isPublished || current.activeReleaseId !== selected)))
      )
        return releases.conflict();
      reviewed = current;
    }
    if (
      publishing &&
      (releases.error() || releases.loading() || selected !== releases.target()?.id)
    )
      return releases.conflict();
    return reviewed;
  };

  protected async saveAll(live = false): Promise<void> {
    if (this.busy() || !this.unsaved()) return;
    this.saving.set(true);
    const version = this.editor()?.hasEdits();
    try {
      const game = await this.save(live);
      if (!game) return;
      if (live) await this.releases()?.publishSelected(game);
      else
        this.toast.success(
          version && this.game()?.isPublished
            ? 'Saved as a new version, which isn’t live yet.'
            : 'Saved.'
        );
    } finally {
      this.saving.set(false);
    }
  }

  /** Puts a version in the editor. */
  protected openVersion(release: string, sure = false): void {
    const editor = this.editor();
    if ((editor?.hasEdits() || editor?.draft.state() === 'conflict') && !sure)
      return this.replacing.set(release);
    this.replacing.set(null);
    void editor?.show(release);
  }

  /** Read the title again, keeping what is being typed. Null when a newer read or a save replaced it. */
  protected readonly reread = async (): Promise<StudioGame | null> => {
    const game = await this.readGame();
    if (game) this.display(game);
    return game;
  };

  /**
   * The worker can activate each validated upload while a game is unpublished. Read the game again
   * before the releases so the active badge, the selection and the private preview follow its
   * activeReleaseId. The details form keeps whatever the publisher is typing.
   */
  protected async buildValidated(upload: GameUpload): Promise<void> {
    const releases = this.releases();
    if (!(await releases?.refreshAll(upload.releaseId))) return;
    this.toast.success(
      upload.releaseId && this.game()?.activeReleaseId === upload.releaseId
        ? 'Version saved. Open the private preview to try it.'
        : 'Version saved. The live one stays until you publish this one.'
    );
  }

  /** The game was deleted: back to the studio, which no longer lists it. */
  protected gameDeleted(game: StudioGame): void {
    this.destroyed = true;
    this.game.set(null);
    this.toast.success(`${game.title} was deleted.`);
    void this.router.navigateByUrl(this.studioLink());
  }
}
