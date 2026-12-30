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
  TabDirective,
  TabListDirective,
  ToastService,
  trackUnsavedChanges,
} from '@jagveerllc/platform/ui';
import { PageTitle } from '@jagveerllc/platform/shell';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { DiscussionComponent } from '../discussion/discussion';
import { StudioMediaEditorComponent } from './studio-media-editor';
import { StudioAchievementsComponent } from './studio-achievements';
import { StudioGameletsComponent } from './studio-gamelets';
import { StudioBoardsComponent } from './studio-boards';
import { StudioPlaysComponent } from './studio-plays';
import { StudioBuildUploadComponent, type GameUpload } from './studio-build-upload';
import { StudioSale, StudioSaleComponent } from './studio-sale';
import { StudioDeleteGameComponent } from './studio-delete-game';
import { isNative, isOpen, studioStatus, type StudioGame } from './studio-game';
import { StudioPeopleComponent } from './studio-people';
import { StudioPublicationComponent } from './studio-publication';
import { StudioReleasesComponent } from './studio-releases';
import { StoryDrafts } from '../story-editor/story-drafts';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

type Part = 'builds' | 'details' | 'scores' | 'gamelets' | 'excerpts' | 'statistics' | 'comments';

/** Where links to a smaller part of the page lead, by its id. */
const SECTIONS: Record<string, Part> = {
  upload: 'builds',
  releases: 'builds',
  description: 'details',
  audience: 'details',
  media: 'details',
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
    StudioReleasesComponent,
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
        <p class="eyebrow">{{ workspace()?.name }}{{ isStory() ? ' · Story' : '' }}</p>
        <h1 class="page-title page-title-small mt-1">{{ item.title }}</h1>
        <p class="mt-2 text-sm text-fg-3" data-testid="title-status">
          {{ status() }}
        </p>
        @if (item.isHidden) {
          <app-hidden-notice class="mt-6">
            Nobody can open this {{ label() }}, and it can’t change. If it is shown again, it is as
            you left it.
          </app-hidden-notice>
        }
        @if (releases()?.retention()?.builds; as removal) {
          <div class="card mt-8 border-warning" role="status" data-testid="retention-notice">
            <h2 class="section-title text-warning-fg">Its versions will be removed</h2>
            <p class="mt-2 text-fg-2">
              @if (removal.reason === 'hidden') {
                A moderator has hidden this {{ label() }}.
              } @else {
                This workspace’s publishing access has ended.
              }
              Under this Ayrport’s retention policy, every version of this {{ label() }} will be
              removed on
              <strong class="text-fg" data-testid="retention-date">{{
                removal.removeAt | regionDate: 'longDate'
              }}</strong>. Download any version you want to keep before then. The {{ label() }}’s
              details and images stay.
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
        @if (isStory() && (!canWrite() || !canPreview())) {
          <p class="notice notice-info mt-6" role="status">
            This Ayrport has paused {{ !canWrite() ? 'story editing' : 'story previews' }}.
          </p>
        }
        @if (!item.isHidden) {
          <app-studio-publication
            class="mt-6 block"
            [base]="base"
            [game]="item"
            [allowed]="canChange() && canWrite()"
            [saving]="details.saving()"
            [detailsChanged]="details.hasEdits()"
            [issue]="details.publishIssue()"
            [access]="details.access()"
            [saveDetails]="saveDetails"
            [releases]="releaseList"
            [media]="mediaEditor"
            [canPreview]="canPreview()"
            [previewPath]="previewPath()"
            [workspaceSlug]="workspace()?.slug ?? ''"
            [excerpts]="instance.storyExcerpts"
            (updated)="display($event)"
            (show)="show($event)"
          />
          @if (item.isPublished && item.price && canSell()) {
            <app-studio-sale class="mt-6" [item]="item" (activate)="releaseList.activate($event)" />
          }
        }

        <div appTabList class="tabs mt-10" [attr.aria-label]="isStory() ? 'Story' : 'Game'">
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
        <div appStudioPart="builds" [open]="tab()">
          @if (isStory() && canWrite() && !item.isHidden) {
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
          <div class="grid items-start gap-6 lg:grid-cols-2">
            @if (workspace() && !item.isHidden) {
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
              class="block scroll-mt-24"
              [base]="base"
              [game]="item"
              [canPublish]="canChange()"
              [canWrite]="canWrite()"
              [canPreview]="canPreview()"
              [previewPath]="previewPath()"
              [workspaceSlug]="workspace()?.slug ?? ''"
              [linkedRelease]="linkedRelease"
              [refreshGame]="reread"
            />
          </div>
        </div>
        <div appStudioPart="details" [open]="tab()">
          <div class="grid items-start gap-6 lg:grid-cols-2">
            <app-studio-details
              #details
              class="block"
              [base]="base"
              [game]="item"
              [team]="workspace()?.kind === 'Team'"
              [canChange]="canChange()"
              [canWrite]="canWrite()"
              [publishing]="publication()?.publishing() ?? false"
              [reread]="reread"
              (saved)="detailsSaved($event)"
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
              <app-studio-media-editor
                #mediaEditor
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
        @if (!isStory()) {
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
            <app-studio-plays [workspaceId]="workspaceId" [gameId]="item.id" />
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
      }
    </section>
  `,
})
export class StudioGamePage implements OnInit, OnDestroy {
  private readonly achievements = viewChild(StudioAchievementsComponent);
  private readonly gamelets = viewChild(StudioGameletsComponent);
  private readonly boards = viewChild(StudioBoardsComponent);
  private readonly media = viewChild(StudioMediaEditorComponent);
  private readonly buildUpload = viewChild(StudioBuildUploadComponent);
  private readonly details = viewChild(StudioDetailsComponent);
  private readonly people = viewChild(StudioPeopleComponent);
  protected readonly releases = viewChild(StudioReleasesComponent);
  protected readonly publication = viewChild(StudioPublicationComponent);

  protected readonly hasEdits = (): boolean => {
    if (!this.game()) return false;
    return !!(
      this.details()?.hasEdits() ||
      this.people()?.hasEdits() ||
      this.achievements()?.hasEdits() ||
      this.gamelets()?.hasEdits() ||
      this.boards()?.hasEdits() ||
      this.media()?.hasEdits() ||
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
  protected readonly label = computed(() => (this.isStory() ? 'story' : 'game'));
  /** This Ayrport takes new versions of it. */
  protected readonly canWrite = computed(() => this.instance.publishes(this.label()));
  protected readonly canPreview = computed(
    () => this.instance.opens(this.label()) && !this.game()?.isHidden
  );
  protected readonly previewPath = computed(() =>
    this.isStory() ? ['/stories', this.gameId, 'read'] : ['/games', this.gameId, 'play']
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
    () => !!this.game()?.creatorSales && !this.game()?.isHidden && this.workspaces.isOwner()
  );
  protected readonly status = computed(
    () => studioStatus({ ...this.game()!, canReturn: false }).name
  );
  private readonly sale = inject(StudioSale);
  protected readonly saveDetails = () => this.details()!.save(true);
  protected readonly tabs = computed((): { id: Part; label: string }[] => {
    const game = this.game();
    if (!game) return [];
    const open = game.isPublished && isOpen(game.audience) && !game.isHidden;
    return [
      { id: 'builds', label: 'Versions' },
      { id: 'details', label: 'Details' },
      ...(this.isStory()
        ? this.instance.storyExcerpts
          ? [{ id: 'excerpts' as const, label: 'Excerpts' }]
          : []
        : [
            { id: 'scores' as const, label: 'Scores' },
            { id: 'gamelets' as const, label: 'Gamelets' },
            ...(game.isPublished || game.activeReleaseId
              ? [{ id: 'statistics' as const, label: 'Statistics' }]
              : []),
          ]),
      ...(open ? [{ id: 'comments' as const, label: 'Comments' }] : []),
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
      if (isNative(game.kind)) {
        void this.router.navigate(['/w', this.workspace()?.slug, 'works', game.id], {
          replaceUrl: true,
        });
        return;
      }
      this.display(game);
      this.open(game.hasValidatedRelease ? 'details' : 'builds');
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

  protected detailsSaved(game: StudioGame): void {
    this.display(game);
    void this.releases()?.load();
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
    if (game.kind === 'story')
      new StoryDrafts(window.indexedDB, this.auth.userId() ?? '', game.id).delete().catch(() => {
        // A browser that keeps nothing has no draft either.
      });
    void this.router.navigateByUrl(this.studioLink());
  }
}
