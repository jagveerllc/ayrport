import { actionLabel, categoryName, chapterOf } from '@/core/artifact';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, type ParamMap, RouterLink } from '@angular/router';
import { combineLatest, firstValueFrom } from 'rxjs';
import { ReportButton } from '@jagveerllc/platform/accounts';
import { AuthService } from '@jagveerllc/platform/auth';
import { PageTitle } from '@jagveerllc/platform/shell';
import { inlineErrors } from '@jagveerllc/platform/http';
import { isOffline, TitleUnavailableComponent } from '@/shared/components/title-unavailable';
import {
  type WorkView,
  commentsOf,
  formatCount,
  keepsProgress,
  likesOf,
  needsNotice,
  workPath,
} from './work-view';
import { textIn, wantedLanguages } from './listing-text';
import { DownloadWork } from './download-work';
import { NameForWork } from './name-for-works';
import { WorkPages } from './work-pages';
import { WorkStatement } from './work-statement';
import { SupportLinkComponent } from '@/shared/components/support-link';
import { ContentNoticeComponent, ContentNotesComponent } from './content-notice';
import { FeatureButton } from './feature-button';
import { MediaSrcDirective, still } from './work-media';
import { WorkAchievementsComponent } from './work-achievements';
import { WorkBoardsComponent } from './work-boards';
import { WorkGalleryComponent } from './work-gallery';
import { DiscussionComponent } from '../discussion/discussion';
import { PreviewsComponent } from './previews';
import { SimilarWorksComponent } from './similar-works';
import { Icon } from '@/shared/components/icon';
import { Buy } from '@/shared/titles/buy';
import { TitleLine } from '@/shared/titles/title-line';
import { MadeBy } from '@/shared/titles/made-by';
import { opening } from '@/shared/titles/opening';
import { SaveRound } from '@/shared/titles/save-round';
import { ShareRound } from '@/shared/titles/share-round';
import { TitleColor, colorBar } from '@/shared/titles/title-color';
import { TitleName } from '@/shared/titles/title-name';
import { WorkLogoComponent } from './work-logo';
import { Instance } from '@/core/instance';
import { labelKeys } from '@/core/labels';
import { WorkLibraries, needsEngine } from '@/core/work-libraries';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

@Component({
  selector: 'app-work-detail',
  imports: [
    RegionDatePipe,
    ReportButton,
    Buy,
    Icon,
    WorkLogoComponent,
    TitleLine,
    MadeBy,
    RouterLink,
    SaveRound,
    ShareRound,
    TitleColor,
    TitleName,
    MediaSrcDirective,
    WorkGalleryComponent,
    WorkBoardsComponent,
    WorkAchievementsComponent,
    PreviewsComponent,
    DiscussionComponent,
    SimilarWorksComponent,
    TitleUnavailableComponent,
    ContentNoticeComponent,
    ContentNotesComponent,
    DownloadWork,
    FeatureButton,
    NameForWork,
    SupportLinkComponent,
    WorkStatement,
  ],
  template: `
    @if (loading()) {
      <p class="page text-fg-2" i18n>Loading artifact…</p>
    } @else if (failure(); as failure) {
      <div class="page">
        <app-title-unavailable [failure]="failure">
          @if (list !== '/') {
            <a class="btn btn-secondary" [routerLink]="list" i18n>Browse artifacts</a>
          }
        </app-title-unavailable>
        @if (isOffline(failure) && workId()) {
          <app-similar-works [workId]="workId()" />
        }
      </div>
    } @else if (notice(); as item) {
      <app-content-notice class="page" [card]="item" (confirmed)="load()" />
    } @else if (work(); as item) {
      @let text = words(item);
      <header class="title-head" [appTitleColor]="item.color">
        <div class="title-words">
          <div class="title-kind">
            <app-title-line [labels]="item.labels" />
            @if (item.maker; as maker) {
              <app-made-by class="title-maker" data-testid="work-maker" [maker]="maker" />
            }
          </div>
          <div>
            <h1
              class="heavy said-by-file"
              dir="auto"
              [attr.lang]="text.language"
              [appTitleName]="text.title"
            >
              {{ text.title }}
            </h1>
            <p class="title-about" dir="auto" [attr.lang]="text.language">
              {{ opening(text.description) }}
            </p>
            <div class="title-actions">
              @if (item.playReturnsAt) {
                <p class="basis-full font-semibold" data-testid="play-paused" i18n>
                  Access is paused until
                  {{
                    item.playReturnsAt
                      | regionDate: { month: 'long', day: 'numeric', timeZone: 'UTC' }
                  }}. This workspace has reached its monthly delivery limit.
                </p>
              } @else if (item.purchase) {
                <app-buy [purchase]="item.purchase" />
              } @else {
                <a
                  class="title-go title-play"
                  data-testid="play"
                  [routerLink]="play(item)"
                  [queryParams]="preview ? { preview: true, release } : { chapter }"
                >
                  <app-icon name="play" [size]="18" />
                  @if (preview) {
                    <ng-container i18n>Open private preview</ng-container>
                  } @else {
                    {{ action(item) }}
                  }
                </a>
              }
              @if (!preview) {
                <app-save-round [card]="item" />
                <app-share-round [title]="text.title" [url]="path(item)" />
              }
            </div>
          </div>
        </div>
        @if (item.media?.gallery?.[0]; as cover) {
          @let picture = still(cover);
          <img
            class="title-picture"
            [attr.width]="picture.width"
            [attr.height]="picture.height"
            [appMediaSrc]="picture.url"
            [mediaPublic]="cover.public"
            [alt]="cover.altText"
            [attr.lang]="item.language"
          />
        } @else {
          <app-work-logo
            class="title-logo"
            [logo]="item.media?.logo"
            [title]="item.title"
            [language]="item.language"
          />
        }
      </header>
      <div class="title-body wrap-anywhere">
        <div>
          @if (preview) {
            <p class="mb-5 text-fg-2">
              <ng-container i18n
                >Only editors can open this private preview. Previews share your saves and
                preferences.</ng-container
              >
              @if (release) {
                <ng-container i18n
                  >Open your selected build above. The details below describe the active
                  release.</ng-container
                >
              }
            </p>
          }
          @if (text.description) {
            <p
              class="title-lead whitespace-pre-line"
              dir="auto"
              [attr.lang]="text.language"
              [attr.data-said]="said(text.description)"
            >
              {{ text.description }}
            </p>
          }
          <app-made-by class="made-by" [maker]="item.maker" />
          @if (item.remixCredit; as credit) {
            <p class="mt-3 text-fg-2" i18n>
              Original creator · <bdi>{{ credit }}</bdi>
            </p>
          }
          <app-content-notes [card]="item" />
          <app-work-gallery
            class="mt-8"
            [images]="item.media?.gallery?.slice(1) ?? []"
            [title]="item.title"
            [language]="item.language"
          />
          @if (opens(item)) {
            <div class="mt-8 flex flex-wrap gap-2">
              <button
                type="button"
                class="chip"
                data-testid="work-like"
                [attr.aria-pressed]="auth.isAuthenticated() ? !!item.liked : null"
                [disabled]="liking()"
                (click)="toggleLike(item)"
              >
                <app-icon name="heart" [solid]="!!item.liked" />
                <span [class.sr-only]="!!item.likes">{{ likeWord(item) }}&ngsp;</span>
                @if (item.likes) {
                  <span data-testid="work-likes">{{ likesOf(item.likes) }}</span>
                }
              </button>
              @if (comments() !== null) {
                <button
                  type="button"
                  class="chip"
                  data-testid="work-comments"
                  (click)="showComments()"
                >
                  <app-icon name="chat" />
                  @if (comments()) {
                    {{ commentsOf(comments() ?? 0) }}
                  } @else {
                    <ng-container i18n>View comments</ng-container>
                  }
                </button>
              }
            </div>
          }
          @if (likeError()) {
            <p class="mt-3 text-danger-fg" role="alert">{{ likeError() }}</p>
          }
          @if (item.file?.display?.howTo; as howTo) {
            <section class="mt-12" aria-labelledby="how-to-play">
              <h2 id="how-to-play" class="section-title" i18n>How to play</h2>
              <p
                class="mt-4 whitespace-pre-line text-fg-2"
                dir="auto"
                [attr.lang]="item.language"
                data-testid="work-controls"
              >
                {{ howTo }}
              </p>
            </section>
          }
          @if (opens(item) && item.file?.chapters?.length) {
            <section class="mt-12" aria-labelledby="chapters">
              <h2 id="chapters" class="section-title" i18n>Chapters</h2>
              <ul class="mt-4 flex flex-wrap gap-2" data-testid="work-chapters">
                @for (one of item.file!.chapters; track one.id) {
                  <li>
                    <a class="chip" [routerLink]="play(item)" [queryParams]="{ chapter: one.id }"
                      ><bdi [attr.lang]="item.language">{{ one.title }}</bdi></a
                    >
                  </li>
                }
              </ul>
            </section>
          }
          @if (item.file?.changes; as changes) {
            <section class="mt-12" aria-labelledby="release-notes">
              <h2 id="release-notes" class="section-title" i18n>
                What's new in <bdi>{{ item.file!.version }}</bdi>
              </h2>
              <p
                class="mt-4 whitespace-pre-line text-fg-2"
                dir="auto"
                [attr.lang]="item.language"
                data-testid="work-release-notes"
              >
                {{ changes }}
              </p>
            </section>
          }
          @if (item.file; as file) {
            <app-work-statement class="mt-12" [file]="file" />
          }
        </div>
        <div>
          @if (inPublic(item)) {
            <app-previews [workId]="item.id" />
          }
          @if (opens(item)) {
            <app-work-boards [workId]="item.id" [language]="item.language" />
            <app-work-achievements [workId]="item.id" [language]="item.language" />
          }
          @if (item.releasedAt || item.plays) {
            <dl class="title-facts" data-testid="work-facts">
              @if (item.plays) {
                <div>
                  <dt i18n>Opens</dt>
                  <dd>{{ formatCount(item.plays) }}</dd>
                </div>
              }
              @if (item.releasedAt) {
                <div>
                  <dt i18n>Latest release</dt>
                  <dd>
                    <time [attr.datetime]="item.releasedAt">{{
                      item.releasedAt | regionDate: 'longDate'
                    }}</time>
                  </dd>
                </div>
              }
            </dl>
          }
          @if (tags(item); as tags) {
            <ul
              class="mt-6 flex flex-wrap gap-2"
              aria-label="Tags"
              i18n-aria-label
              data-testid="work-tags"
            >
              @for (tag of tags; track tag.name) {
                <li>
                  <a
                    class="chip min-h-9 px-4 text-sm"
                    [routerLink]="list"
                    [queryParams]="tag.query"
                    >{{ tag.name }}</a
                  >
                </li>
              }
            </ul>
          }
          @if (!preview) {
            <a
              class="btn btn-secondary mt-6"
              routerLink="/collections"
              [queryParams]="{ mine: true, add: item.id }"
              i18n
              >Add to collection</a
            >
            <app-download-work [work]="item" />
            <app-name-for-work [work]="item" (changed)="boards()?.reload()" />
          }
          <app-support-link [url]="item.supportUrl" [tip]="item.tip" />
          @if (!auth.isAuthenticated() && !item.purchase && keepsProgress(item.file)) {
            <p class="mt-6 text-fg-3" i18n>Sign in to save your progress across devices.</p>
          }
        </div>
        @if (!preview) {
          <div class="wide">
            @if (inPublic(item) && !item.purchase) {
              <app-discussion
                tabindex="-1"
                class="block max-w-3xl scroll-mt-24"
                [workId]="item.id"
                [workTitle]="item.title"
                (countChange)="comments.set($event)"
              />
            }
            <app-similar-works [workId]="item.id" />
            <div class="mt-16">
              <app-report-button
                heading="Report this artifact"
                i18n-heading
                kind="title"
                [itemId]="item.id"
              />
              <app-feature-button [card]="item" />
            </div>
          </div>
        }
      </div>
    }
  `,
})
export class WorkDetailPage {
  private readonly http = inject(HttpClient);
  private readonly pages = inject(WorkPages);
  private readonly libraries = inject(WorkLibraries);
  private readonly route = inject(ActivatedRoute);
  protected readonly still = still;
  protected readonly auth = inject(AuthService);
  private readonly title = inject(PageTitle);
  protected readonly action = actionLabel;
  protected readonly work = signal<WorkView | null>(null);
  /** The work, while its content notes have to be confirmed first. */
  protected readonly notice = computed(() => {
    const work = this.work();
    return work && needsNotice(work) ? work : null;
  });
  protected readonly loading = signal(true);
  /** Why the page can't show the work. */
  protected readonly failure = signal<unknown>(null);
  protected readonly workId = signal('');
  protected readonly isOffline = isOffline;
  private readonly instance = inject(Instance);
  /** Where the list of works is, or the front page where works aren't listed. */
  protected readonly list = this.instance.listPath;
  /** The labels that the first line doesn't have, then those of the publisher's own words that no label says. Null without any. */
  protected readonly tags = (work: WorkView) => {
    const known = this.instance.labels;
    const named = this.instance.lists ? known.named(labelKeys(work.labels)) : [];
    const said = new Set(named.map(({ name }) => name.toLowerCase()));
    const labels = named
      .filter(({ key }) => !known.main?.labels.some((label) => label.key === key))
      .map(({ key, name }) => ({ name, query: { label: key } }));
    const categories = this.instance.lists
      ? (work.categories ?? []).map((category) => ({
          name: categoryName(category),
          query: { category },
        }))
      : [];
    const all = [
      ...categories,
      ...labels,
      ...(work.tags ?? [])
        .filter((tag) => !said.has(tag.toLowerCase()))
        .map((tag) => ({ name: tag, query: { q: tag } })),
    ];
    return all.length ? all : null;
  };
  private readonly languages = wantedLanguages();
  /** The title and description in the person's language. */
  protected readonly words = (work: WorkView) => textIn(work, this.languages);
  protected readonly path = workPath;
  /** A maker's own test has the address by ID: they may not see who publishes the title. */
  protected readonly play = (work: WorkView) =>
    `${workPath(this.preview ? { id: work.id } : work)}/open`;
  /** Where the person goes on after a preview. */
  protected chapter: string | null = null;
  protected preview = false;
  protected release: string | null = null;
  /** What comes with playing it is there for whoever may play it. */
  protected readonly opens = (work: WorkView) => !this.preview && !work.purchase;
  /** What a private title has none of: the ways in from Explore, and comments. */
  protected readonly inPublic = (work: WorkView) => !this.preview && work.public !== false;
  protected readonly opening = opening;
  /** Whether the first screen of a phone has said all of it. */
  protected readonly said = (text: string) => opening(text) === text.trim() || null;
  protected readonly commentsOf = commentsOf;
  protected readonly likesOf = likesOf;
  protected readonly likeWord = ({ liked }: WorkView) =>
    liked ? $localize`Liked` : $localize`Like`;
  protected readonly formatCount = formatCount;
  protected readonly liking = signal(false);
  protected readonly likeError = signal('');
  protected readonly comments = signal<number | null>(null);
  protected readonly boards = viewChild(WorkBoardsComponent);
  protected readonly keepsProgress = keepsProgress;
  private readonly discussion = viewChild(DiscussionComponent, { read: ElementRef });
  /** Answers about a work the page has left are dropped. */
  private request = 0;
  private params: ParamMap = this.route.snapshot.paramMap;

  constructor() {
    colorBar(() => {
      const work = this.work();
      return work && !this.notice() ? (work.color ?? null) : undefined;
    });
    // "More like this" opens another work on this same page, so it follows the address.
    combineLatest([this.route.paramMap, this.route.queryParamMap])
      .pipe(takeUntilDestroyed())
      .subscribe(([params, query]) => {
        this.chapter = chapterOf(query);
        this.preview = query.get('preview') === 'true';
        this.release = this.preview ? query.get('release') : null;
        this.params = params;
        void this.load();
      });
    // Somebody else signed in, or nobody is any more: what they bought and liked is another answer.
    let viewer = this.auth.userId();
    effect(() => {
      const now = this.auth.userId();
      if (now === viewer) return;
      viewer = now;
      untracked(() => void this.load());
    });
  }

  protected showComments(): void {
    this.discussion()?.nativeElement.focus();
  }

  protected async load(): Promise<void> {
    this.comments.set(null);
    const request = ++this.request;
    this.loading.set(true);
    this.failure.set(null);
    this.workId.set(this.params.get('workId') ?? '');
    this.work.set(null);
    this.likeError.set('');
    this.liking.set(false);
    try {
      const work = await this.pages.load(this.params, { test: this.preview });
      if (request !== this.request) return;
      this.workId.set(work.id);
      this.work.set(work);
      if (needsEngine(work.file)) this.libraries.soon(true);
      this.title.set(this.words(work).title);
    } catch (error) {
      if (request === this.request) this.failure.set(error);
    } finally {
      if (request === this.request) this.loading.set(false);
    }
  }

  protected async toggleLike(work: WorkView): Promise<void> {
    if (!this.auth.isAuthenticated()) {
      void this.auth.login();
      return;
    }
    if (this.liking()) return;
    const request = this.request;
    this.liking.set(true);
    this.likeError.set('');
    const url = `/api/works/${encodeURIComponent(work.id)}/like`;
    try {
      const like = await firstValueFrom(
        work.liked
          ? this.http.delete<{ liked: boolean; likes: number }>(url, inlineErrors())
          : this.http.put<{ liked: boolean; likes: number }>(url, null, inlineErrors())
      );
      if (request !== this.request) return;
      this.work.update((current) =>
        current?.id === work.id ? { ...current, liked: like.liked, likes: like.likes } : current
      );
    } catch (error) {
      if (request !== this.request) return;
      this.likeError.set(
        error instanceof HttpErrorResponse && error.status === 429
          ? $localize`Please wait a moment before trying again.`
          : $localize`Your like could not be saved. Please try again.`
      );
    } finally {
      if (request === this.request) this.liking.set(false);
    }
  }
}
