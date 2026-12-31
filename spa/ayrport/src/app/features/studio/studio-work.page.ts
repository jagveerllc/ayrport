import { HiddenNotice } from '@jagveerllc/platform/accounts';
import { StudioDetailsComponent } from './studio-details';
import { StudioDownloadComponent } from './studio-download';
import { Location, NgTemplateOutlet } from '@angular/common';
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
import { ActivatedRoute, Router } from '@angular/router';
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
import { RemixCredit } from '../remixes/remix-credit';
import { DiscussionComponent } from '../discussion/discussion';
import { StudioMediaEditorComponent } from './studio-media-editor';
import { StudioAchievementsComponent } from './studio-achievements';
import { StudioPreviewsComponent } from './studio-previews';
import { StudioBoardsComponent } from './studio-boards';
import { StudioPlaysComponent } from './studio-plays';
import { StudioBuildUploadComponent } from './studio-build-upload';
import { StudioSale, StudioSaleComponent } from './studio-sale';
import { StudioDeleteWorkComponent } from './studio-delete-work';
import { WORDS, isOpen, studioStatus, type StudioWork, type WorkRelease } from './studio-work';
import { StudioPeopleComponent } from './studio-people';
import { StudioRemix } from './studio-remix';
import { StudioPublicationComponent } from './studio-publication';
import { StudioReleasesComponent } from './studio-releases';
import { StudioStatementComponent } from './studio-statement';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { StudioCheck } from '../artifact/check';
import { ContentsForm } from '../artifact/contents-form';
import { textIn } from '../artifact/contents';
import { StudioMake } from '../artifact/make';
import { MediaForm } from '../artifact/media-form';
import { NewVersion } from '../artifact/new-version';
import { DraftNotices } from '../artifact/notices';
import { reasonOf } from '../artifact/reason';
import { OpenedWork, ProjectSession } from '../artifact/project-session';
import type { DraftPage } from './draft-guard';
import type { WorkUpload } from './uploads';

type Part = 'make' | 'check' | 'publish' | 'scores' | 'previews' | 'statistics' | 'comments';

/** Where links to a smaller part of the page lead, by its id. */
const SECTIONS: Record<string, Part> = Object.fromEntries(
  [
    'new-version',
    'publication',
    'listing',
    'credits',
    'before',
    'pictures',
    'statement',
    'audience',
    'media',
    'upload',
    'releases',
    'remix',
  ].map((id) => [id, 'publish'])
);
/** How long nobody changes anything before the draft is checked again. */
const REST_MS = 600;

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
  selector: 'app-studio-work',
  providers: [StudioSale],
  imports: [
    ContentsForm,
    DraftNotices,
    MediaForm,
    NewVersion,
    NgTemplateOutlet,
    RemixCredit,
    StudioCheck,
    StudioMake,
    RegionDatePipe,
    BackLink,
    DiscussionComponent,
    StudioPartDirective,
    TabDirective,
    TabListDirective,
    StudioMediaEditorComponent,
    StudioPlaysComponent,
    StudioBoardsComponent,
    StudioAchievementsComponent,
    StudioPreviewsComponent,
    HiddenNotice,
    StudioDetailsComponent,
    StudioDownloadComponent,
    StudioBuildUploadComponent,
    StudioSaleComponent,
    StudioDeleteWorkComponent,
    StudioPeopleComponent,
    StudioPublicationComponent,
    StudioRemix,
    StudioReleasesComponent,
    StudioStatementComponent,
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
      } @else if (work(); as item) {
        <p class="eyebrow">{{ workspace()?.name }} · {{ words.name }}</p>
        <h1 class="page-title page-title-small mt-1">{{ title() }}</h1>
        <p class="mt-2 text-sm text-fg-3">
          <span data-testid="title-status">{{ status() }}</span>
          @if (draftState(); as state) {
            · <span role="status" data-testid="draft-state">{{ state }}</span>
          }
        </p>
        @if (item.remixCredit; as credit) {
          <app-remix-credit [credit]="credit" />
        }
        @if (item.isHidden) {
          <app-hidden-notice class="mt-6">
            Nobody can open this {{ words.name }}, and it can’t change. If it is shown again, it is
            as you left it.
          </app-hidden-notice>
        }
        @if (releases()?.retention()?.builds; as removal) {
          <div class="card mt-8 border-warning" role="status" data-testid="retention-notice">
            <h2 class="section-title text-warning-fg">Its versions will be removed</h2>
            <p class="mt-2 text-fg-2">
              @if (removal.reason === 'hidden') {
                A moderator has hidden this {{ words.name }}.
              } @else {
                This workspace’s publishing access has ended.
              }
              Under this Ayrport’s retention policy, every version of this {{ words.name }} will be
              removed on
              <strong class="text-fg" data-testid="retention-date">{{
                removal.removeAt | regionDate: 'longDate'
              }}</strong>.
              @if (!item.remixCredit) {
                Download any version you want to keep before then.
              }
              The {{ words.name }}’s details and images stay.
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
        @if (project(); as session) {
          <app-draft-notices [session]="session" />
        }

        <div appTabList class="tabs mt-10" [attr.aria-label]="'Parts of this ' + words.name">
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
        @if (project(); as session) {
          <div appStudioPart="make" [open]="tab()">
            @if (opened().has('make')) {
              <app-studio-make
                [session]="session"
                [work]="item"
                [versions]="releaseList.releases()"
                [visible]="tab() === 'make'"
                (go)="show($event)"
              />
            }
          </div>
          <div appStudioPart="check" [open]="tab()">
            @if (opened().has('check')) {
              <app-studio-check [session]="session" (show)="show($event)" />
            }
          </div>
        }
        <div appStudioPart="publish" [open]="tab()" class="space-y-6">
          @if (project(); as session) {
            <app-new-version
              class="block"
              [session]="session"
              [work]="item"
              [versions]="releaseList.releases()"
              [allowed]="canChange() && !releaseList.loading() && !busy()"
              [blocked]="versionIssue()"
              [open]="details.audience() === 'Public'"
              [access]="details.access()"
              (show)="show($event)"
              (saved)="versionSaved($event)"
            />
          }
          @if (!item.isHidden) {
            <!-- Before the first version, the card above has all of it. -->
            <app-studio-publication
              id="publication"
              tabindex="-1"
              class="block scroll-mt-24"
              [hidden]="!item.hasVersion && !!project()?.project()"
              [base]="base"
              [work]="item"
              [allowed]="canChange() && canWrite"
              [busy]="busy()"
              [unsaved]="unsaved()"
              [issue]="publishIssue()"
              [access]="details.access()"
              [audience]="details.audience()"
              [paid]="details.form.paid"
              [save]="save"
              [releases]="releaseList"
              [media]="media()"
              [canPreview]="canPreview()"
              (updated)="display($event)"
              (show)="show($event)"
            />
            @if (item.isPublished && item.price && canSell()) {
              <app-studio-sale
                class="block"
                [item]="item"
                (activate)="releaseList.publish($event)"
              />
            }
          }
          <div class="grid items-start gap-6 lg:grid-cols-2">
            <app-studio-details
              #details
              class="block"
              [base]="base"
              [work]="item"
              [team]="workspace()?.kind === 'Team'"
              [canChange]="canChange()"
              [canWrite]="canWrite"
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
                  [work]="item"
                  [canEdit]="canPublish()"
                />
              }
              @if (!item.remixCredit) {
                <app-studio-download
                  class="block"
                  [base]="base"
                  [work]="item"
                  [canEdit]="canChange() && canWrite && !item.isHidden"
                  [reread]="reread"
                  (saved)="display($event)"
                />
              }
              <app-studio-media-editor
                id="media"
                tabindex="-1"
                class="block scroll-mt-24"
                [base]="base"
                [canEdit]="canChange() && canWrite"
                [canUpload]="canWrite"
                [isPublic]="isOpen(item.audience)"
                (changed)="releases()?.refreshAll()"
              />
            </div>
          </div>
          @if (project()?.project() && opened().has('publish')) {
            <app-contents-form class="block" [session]="project()!" />
            <app-media-form class="block" [session]="project()!" />
          } @else if (!project() || item.hasVersion) {
            <app-studio-statement
              id="statement"
              tabindex="-1"
              class="block scroll-mt-24"
              [release]="releaseList.target()"
              [canMake]="!!project()"
              (make)="show('make')"
            />
          }
          <div class="grid items-start gap-6 lg:grid-cols-2">
            <app-studio-releases
              #releaseList
              id="releases"
              tabindex="-1"
              class="block min-w-0 scroll-mt-24"
              [base]="base"
              [work]="item"
              [canPublish]="canChange()"
              [canWrite]="canWrite"
              [canPreview]="canPreview()"
              [linkedRelease]="linkedRelease"
              [refreshWork]="reread"
              [canOpen]="!!project() && !project()!.locked() && !item.remixCredit"
              [replacesDraft]="!!project()?.project()"
              (opened)="openVersion($event)"
            />
            @if (!item.isHidden && !item.remixCredit) {
              <section id="upload" tabindex="-1" class="card scroll-mt-24">
                <h2 class="section-title mb-2">Upload a version</h2>
                <app-studio-build-upload
                  [workspaceId]="workspaceId"
                  [workId]="item.id"
                  [canPublish]="canChange()"
                  [available]="canWrite"
                  (validated)="buildValidated($event)"
                />
              </section>
            }
          </div>
          @if (
            workspaces.isOwner() &&
            !item.remixCredit &&
            (item.hasRemixGrant ||
              (item.isPublished &&
                !item.isHidden &&
                !item.price &&
                !item.paid &&
                item.content?.audience === 'everyone' &&
                item.audience === 'Public' &&
                instance.canRemix))
          ) {
            <app-studio-remix
              id="remix"
              tabindex="-1"
              class="block scroll-mt-24"
              [base]="base"
              [work]="item"
            />
          }
          @if (workspaces.canManage() && !item.isHidden) {
            <app-studio-delete-work
              class="block"
              [base]="base"
              [slug]="item.slug"
              [title]="item.title"
              [sold]="item.paid ?? false"
              (deleted)="workDeleted(item)"
            />
          }
        </div>
        <div appStudioPart="scores" [open]="tab()" class="space-y-6">
          @if (opened().has('scores')) {
            <ng-container [ngTemplateOutlet]="chosen" />
            @if (releaseList.target(); as version) {
              <app-studio-boards
                class="block"
                [base]="base"
                [release]="version.id"
                [canEdit]="canChange()"
              />
              <app-studio-achievements class="block" [base]="base" [release]="version.id" />
            }
          }
        </div>
        <div appStudioPart="previews" [open]="tab()">
          @if (opened().has('previews')) {
            <ng-container [ngTemplateOutlet]="chosen" />
            @if (releaseList.target(); as version) {
              <app-studio-previews
                [base]="base"
                [workId]="item.id"
                [workTitle]="item.title"
                [release]="version.id"
                [canEdit]="canChange()"
                [inExplore]="
                  item.isPublished &&
                  item.audience === 'Public' &&
                  item.activeReleaseId === version.id
                "
              />
            }
          }
        </div>
        <ng-template #chosen>
          <p class="mb-4 text-sm text-fg-2" data-testid="chosen-version">
            @if (releaseList.target(); as version) {
              Version {{ version.version }} ·
              {{ item.isPublished && item.activeReleaseId === version.id ? 'Live' : 'Not live' }}
              @if (releaseList.releases().length > 1) {
                ·
                <button type="button" class="link" (click)="show('releases')">
                  Choose another version
                </button>
              }
            } @else if (releaseList.loading()) {
              Loading versions…
            } @else {
              {{
                releaseList.error() || 'Save a version first. It can be tried before it is live.'
              }}
            }
          </p>
        </ng-template>
        <div appStudioPart="statistics" [open]="tab()">
          @if (opened().has('statistics')) {
            <app-studio-plays [workspaceId]="workspaceId" [item]="item" [seller]="canSell()" />
          }
        </div>
        <div appStudioPart="comments" [open]="tab()" class="card">
          @if (opened().has('comments')) {
            <app-discussion [workId]="item.id" [workTitle]="item.title" [management]="true" />
          }
        </div>
        @if (unsaved() || busy()) {
          <div class="save-bar" data-testid="save-bar">
            <p class="min-w-0 flex-1 text-sm" role="status">{{ saveNote() }}</p>
            <button
              type="submit"
              form="details-form"
              class="btn btn-primary min-h-11"
              [disabled]="busy() || !!details.issue() || !canChange()"
            >
              {{ item.isPublished ? 'Update live listing' : 'Save' }}
            </button>
          </div>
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
export class StudioWorkPage implements OnInit, OnDestroy, DraftPage {
  protected readonly media = viewChild(StudioMediaEditorComponent);
  private readonly buildUpload = viewChild(StudioBuildUploadComponent);
  private readonly details = viewChild(StudioDetailsComponent);
  private readonly people = viewChild(StudioPeopleComponent);
  protected readonly releases = viewChild(StudioReleasesComponent);
  private readonly publication = viewChild(StudioPublicationComponent);

  protected readonly hasEdits = (): boolean => {
    if (!this.work()) return false;
    return !!(
      this.details()?.hasEdits() ||
      this.people()?.hasEdits() ||
      this.media()?.hasEdits() ||
      this.buildUpload()?.hasEdits()
    );
  };

  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly injector = inject(Injector);
  protected readonly linkedRelease = this.route.snapshot.queryParamMap?.get('release') || null;
  private readonly router = inject(Router);
  /** What somebody just made this title of. Only the navigation that leads here has it. */
  private readonly handed = this.router.getCurrentNavigation()?.extras.info;
  private readonly history = inject(PageHistory);
  private readonly location = inject(Location);
  private readonly document = inject(DOCUMENT);
  private readonly toast = inject(ToastService);
  private readonly pageTitle = inject(PageTitle);
  protected readonly auth = inject(AuthService);
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly instance = inject(Instance);
  protected readonly isOpen = isOpen;
  protected readonly words = WORDS;
  /** This Ayrport takes new versions of it. */
  protected readonly canWrite = this.instance.publishes;
  protected readonly canPreview = computed(() => this.instance.opens && !this.work()?.isHidden);
  /** The route's workspace, made current by the `/w/:slug` guard. */
  protected readonly workspace = this.workspaces.current;
  protected readonly canPublish = this.workspaces.canPublish;
  protected readonly canChange = computed(() => this.canPublish() && !this.work()?.isHidden);
  /** The Studio, with the search that this title was found by. */
  protected readonly studioLink = computed(() => {
    const path = this.workspace() ? `/w/${this.workspace()!.slug}` : '/studio';
    return this.history.openedFrom(path) ?? path;
  });
  protected readonly workspaceId = this.workspace()?.id ?? '';
  private readonly workId = this.route.snapshot.paramMap.get('workId') ?? '';
  protected readonly base = `/api/workspaces/${encodeURIComponent(this.workspaceId)}/works/${encodeURIComponent(this.workId)}`;
  protected readonly work = signal<StudioWork | null>(null);
  /** Its draft, where this Ayrport has the editor. */
  private readonly session =
    this.instance.artifactStudioEnabled && this.canWrite ? new ProjectSession() : null;
  protected readonly project = computed(() => (this.work()?.isHidden ? null : this.session));
  /** What the draft calls itself, which people see once it is a version. */
  protected readonly title = computed(
    () => textIn(this.project()?.list(), 'title') || (this.work()?.title ?? '')
  );
  protected readonly draftState = computed(() => {
    const draft = this.project()?.draft;
    if (draft?.state() === 'saved') return 'Saved';
    if (draft?.state() !== 'saving') return '';
    const count = draft.sending();
    return count ? `Saving, ${count} ${count === 1 ? 'file' : 'files'} to go…` : 'Saving…';
  });
  protected readonly canSell = computed(
    () =>
      !!this.work()?.creatorSales &&
      !this.work()?.remixCredit &&
      !this.work()?.isHidden &&
      this.workspaces.isOwner()
  );
  protected readonly status = computed(
    () => studioStatus({ ...this.work()!, canReturn: false }).name
  );
  private readonly sale = inject(StudioSale);
  private readonly saving = signal(false);
  protected readonly busy = computed(
    () => this.saving() || !!this.details()?.saving() || !!this.publication()?.publishing()
  );
  protected readonly freePart = computed(() => this.sale.offer()?.sampleIssue ?? '');
  protected readonly tabs = computed((): { id: Part; label: string }[] => {
    const work = this.work();
    if (!work) return [];
    const open = work.isPublished && isOpen(work.audience) && !work.isHidden;
    const statistics = { id: 'statistics' as const, label: 'Statistics' };
    return [
      ...(this.project()
        ? [
            { id: 'make' as const, label: 'Make' },
            { id: 'check' as const, label: 'Check' },
          ]
        : []),
      { id: 'publish', label: 'Publish' },
      { id: 'scores', label: 'Scores' },
      { id: 'previews', label: 'Previews' },
      ...(work.isPublished || work.activeReleaseId ? [statistics] : []),
      ...(open ? [{ id: 'comments' as const, label: 'Comments' }] : []),
    ];
  });
  /** The tabs opened so far, the current one last. The rest load nothing yet. */
  protected readonly opened = signal<ReadonlySet<Part>>(new Set());
  protected readonly tab = computed((): Part => {
    const current = [...this.opened()].at(-1);
    return this.tabs().find((tab) => tab.id === current)?.id ?? 'publish';
  });
  protected readonly loading = signal(true);
  protected readonly pageError = signal('');
  private destroyed = false;
  private workRead = 0;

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
        this.work.set(null);
        this.pageError.set('Your access changed. Reopen this title from your studio.');
      }
    });
    effect((cleanup) => {
      const session = this.project();
      if (!session?.project() || session.checked() || session.locked()) return;
      if (this.tab() !== 'check' && this.tab() !== 'publish') return;
      const timer = setTimeout(
        () => void session.check().catch((error) => session.problem.set(reasonOf(error))),
        REST_MS
      );
      cleanup(() => clearTimeout(timer));
    });
    effect(() => {
      const work = this.work();
      if (work && this.canSell()) untracked(() => this.sale.load(work.id));
    });
  }

  ngOnInit(): void {
    void this.load();
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  private async load(): Promise<void> {
    if (!this.workspaceId || !this.workId) {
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
      const work = await this.readWork();
      if (!work) return;
      if (!this.instance.publishes && !this.instance.opens) {
        this.pageError.set('This artifact is unavailable on this Ayrport.');
        return;
      }
      this.display(work);
      const session = this.project();
      const { handed } = this;
      const made = handed instanceof OpenedWork && handed.work === work.id ? handed : null;
      const there = await session?.run('Opening', () => session.open(work, made?.opened));
      if (there && made?.idea) void session?.asks.begin(made.idea);
      // A finished file that was just uploaded has its version.
      this.open(this.linkedRelease || !session || !session.project() ? 'publish' : 'make');
      // The router scrolled before the work was here.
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
  private readWork(): Promise<StudioWork | null> {
    const request = ++this.workRead;
    const current = () => !this.destroyed && request === this.workRead;
    return firstValueFrom(
      this.http.get<StudioWork>(this.base, inlineErrors()).pipe(
        map((work) => (current() ? work : null)),
        catchError((error) => (current() ? throwError(() => error) : of(null)))
      )
    );
  }

  /** Shows the title as an answer has it. The details keep what somebody is typing. */
  protected display(work: StudioWork): void {
    if (this.destroyed || work === this.work()) return;
    this.workRead++;
    this.work.set(work);
    this.session?.work.set(work);
    this.pageTitle.set(`${work.title} · Studio`);
  }

  protected unsaved(): boolean {
    return !!this.details()?.hasEdits();
  }

  protected publishIssue(): string {
    return this.work()?.isPublished ? '' : (this.details()?.publishIssue() ?? '');
  }

  /** Why the next version can't go live at once. */
  protected versionIssue(): string {
    if (!this.canWrite) return 'This Ayrport takes no new versions right now.';
    if (this.releases()?.awaitsReview('new'))
      return 'People may have bought it, so a new version is reviewed first. Save it, then send it for review.';
    return this.publishIssue();
  }

  saveDraft(): Promise<void> {
    return this.session?.draft.leave() ?? Promise.resolve();
  }

  protected saveNote(): string {
    if (!this.canChange()) return 'Publishing is paused.';
    if (this.busy()) return 'Saving…';
    return (
      this.details()?.issue() ||
      (this.work()?.isPublished
        ? 'Saving updates the live listing immediately.'
        : 'You have changes that aren’t saved.')
    );
  }

  /** Publishing requires the same release that the editor reviewed before saving details. */
  protected readonly save = async (publishing = true): Promise<StudioWork | null> => {
    const details = this.details()!;
    const releases = this.releases()!;
    const selected = releases.selectedId();
    let reviewed = this.work()!;
    if (details.hasEdits() || (publishing && reviewed.audience === 'Private')) {
      const saved = await details.save();
      if (!saved) return null;
      reviewed = saved;
    }
    if (
      publishing &&
      (releases.error() ||
        releases.loading() ||
        selected !== releases.selectedId() ||
        selected !== releases.target()?.id)
    )
      return releases.conflict();
    return reviewed;
  };

  protected async saveAll(): Promise<void> {
    if (this.busy() || !this.unsaved()) return;
    this.saving.set(true);
    try {
      if (await this.save(false)) this.toast.success('Saved.');
    } finally {
      this.saving.set(false);
    }
  }

  /** Read the title again, keeping what is being typed. Null when a newer read or a save replaced it. */
  protected readonly reread = async (): Promise<StudioWork | null> => {
    const work = await this.readWork();
    if (work) this.display(work);
    return work;
  };

  /** A finished file became a version. The draft stays as it is. */
  protected async buildValidated(upload: WorkUpload): Promise<void> {
    if (!(await this.releases()?.refreshAll(upload.releaseId))) return;
    this.toast.success('Version saved. Nobody else gets it before you publish it.');
    const session = this.project();
    // A new version ends what others can save over it, so the draft is compared again.
    if (session?.project() && !session.draft.unsaved()) await session.reopen();
  }

  /** The draft became a version, and with the same press goes live. */
  protected async versionSaved({
    release,
    publish,
  }: {
    release: string;
    publish: boolean;
  }): Promise<void> {
    const releases = this.releases();
    if (!(await releases?.refreshAll(release))) return;
    if (!publish) this.toast.success('Version saved. Nobody else gets it before you publish it.');
    else if (this.work()?.isPublished) await releases!.publishSelected();
    else await this.publication()?.toggle();
  }

  protected async openVersion(version: WorkRelease): Promise<void> {
    const session = this.project();
    if (await session?.run('Opening', () => session.openVersion(version))) this.show('make');
  }

  /** The work was deleted: back to the studio, which no longer lists it. */
  protected workDeleted(work: StudioWork): void {
    this.destroyed = true;
    this.work.set(null);
    this.toast.success(`${work.title} was deleted.`);
    void this.router.navigateByUrl(this.studioLink());
  }
}
