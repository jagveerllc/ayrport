import { actionLabel, categoryName, continuationOf } from '@/core/artifact';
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
import { ActivatedRoute, RouterLink } from '@angular/router';
import { combineLatest, firstValueFrom } from 'rxjs';
import { ReportButton } from '@jagveerllc/platform/accounts';
import { AuthService } from '@jagveerllc/platform/auth';
import { PageTitle } from '@jagveerllc/platform/shell';
import { inlineErrors } from '@jagveerllc/platform/http';
import { isOffline, TitleUnavailableComponent } from '@/shared/components/title-unavailable';
import {
  type GameCard,
  INPUT_DEVICES,
  chosenOf,
  commentsOf,
  formatCount,
  likesOf,
  needsNotice,
} from './game-card';
import { SupportLinkComponent } from '@/shared/components/support-link';
import { ContentNoticeComponent, ContentNotesComponent } from './content-notice';
import { FeatureButton } from './feature-button';
import { MediaSrcDirective, still } from './game-media';
import { GameAchievementsComponent } from './game-achievements';
import { GameBoardsComponent } from './game-boards';
import { GameGalleryComponent } from './game-gallery';
import { DiscussionComponent } from '../discussion/discussion';
import { GameletsComponent } from './gamelets';
import { SimilarGamesComponent } from './similar-games';
import { Icon } from '@/shared/components/icon';
import { Buy } from '@/shared/titles/buy';
import { KindLine } from '@/shared/titles/kind-line';
import { MadeBy } from '@/shared/titles/made-by';
import { opening } from '@/shared/titles/opening';
import { SaveRound } from '@/shared/titles/save-round';
import { ShareRound } from '@/shared/titles/share-round';
import { TitleColor, colorBar } from '@/shared/titles/title-color';
import { TitleName } from '@/shared/titles/title-name';
import { GameLogoComponent } from './game-logo';
import { Instance } from '@/core/instance';
import { labelKeys } from '@/core/labels';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

@Component({
  selector: 'app-game-detail',
  imports: [
    RegionDatePipe,
    ReportButton,
    Buy,
    Icon,
    GameLogoComponent,
    KindLine,
    MadeBy,
    RouterLink,
    SaveRound,
    ShareRound,
    TitleColor,
    TitleName,
    MediaSrcDirective,
    GameGalleryComponent,
    GameBoardsComponent,
    GameAchievementsComponent,
    GameletsComponent,
    DiscussionComponent,
    SimilarGamesComponent,
    TitleUnavailableComponent,
    ContentNoticeComponent,
    ContentNotesComponent,
    FeatureButton,
    SupportLinkComponent,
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
        @if (isOffline(failure)) {
          <app-similar-games [gameId]="gameId()" />
        }
      </div>
    } @else if (notice(); as item) {
      <app-content-notice class="page" [card]="item" (confirmed)="load(item.id)" />
    } @else if (game(); as item) {
      <header class="title-head" [appTitleColor]="item.color">
        <div class="title-words">
          <div class="title-kind">
            <app-kind-line of="game" [labels]="item.labels" />
            @if (item.maker; as maker) {
              <app-made-by class="title-maker" data-testid="game-maker" [maker]="maker" />
            }
          </div>
          <div>
            <h1 class="heavy" [appTitleName]="item.title">{{ item.title }}</h1>
            <p class="title-about">{{ opening(item.description) }}</p>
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
                  [routerLink]="['/artifacts', item.id, 'open']"
                  [queryParams]="preview ? { preview: true, release } : continuation"
                >
                  <app-icon name="play" [size]="18" />
                  @if (preview) {
                    <ng-container i18n>Open private preview</ng-container>
                  } @else {
                    {{ action(item.artifact) }}
                  }
                </a>
              }
              @if (!preview) {
                <app-save-round [card]="item" />
                <app-share-round [title]="item.title" [url]="'/artifacts/' + item.id" />
              }
            </div>
          </div>
        </div>
        @if (item.media?.gallery?.[0]; as cover) {
          <img
            class="title-picture"
            [appMediaSrc]="still(cover).url"
            [mediaPublic]="cover.public"
            [alt]="cover.altText"
          />
        } @else {
          <app-game-logo class="title-logo" [logo]="item.media?.logo" [title]="item.title" />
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
          @if (item.description) {
            <p class="title-lead" [attr.data-said]="said(item.description)">
              {{ item.description }}
            </p>
          }
          <app-made-by class="made-by" [maker]="item.maker" />
          @if (item.remixCredit; as credit) {
            <p class="mt-3 text-fg-2" i18n>
              Original creator · <bdi>{{ credit }}</bdi>
            </p>
          }
          <app-content-notes [card]="item" />
          <app-game-gallery
            class="mt-8"
            [images]="item.media?.gallery?.slice(1) ?? []"
            [title]="item.title"
          />
          @if (opens(item)) {
            <div class="mt-8 flex flex-wrap gap-2">
              <button
                type="button"
                class="chip"
                data-testid="game-like"
                [attr.aria-pressed]="auth.isAuthenticated() ? !!item.liked : null"
                [disabled]="liking()"
                (click)="toggleLike(item)"
              >
                <app-icon name="heart" [solid]="!!item.liked" />
                <span [class.sr-only]="!!item.likes">{{ likeWord(item) }}&ngsp;</span>
                @if (item.likes) {
                  <span data-testid="game-likes">{{ likesOf(item.likes) }}</span>
                }
              </button>
              @if (comments() !== null) {
                <button
                  type="button"
                  class="chip"
                  data-testid="game-comments"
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
          @if (item.controls) {
            <section class="mt-12" aria-labelledby="how-to-play">
              <h2 id="how-to-play" class="section-title" i18n>How to play</h2>
              <p class="mt-4 whitespace-pre-line text-fg-2" data-testid="game-controls">
                {{ item.controls }}
              </p>
            </section>
          }
          @if (item.release?.notes; as notes) {
            <section class="mt-12" aria-labelledby="release-notes">
              <h2 id="release-notes" class="section-title">
                @if (item.release?.version; as version) {
                  <ng-container i18n>What's new in {{ version }}</ng-container>
                } @else {
                  <ng-container i18n>What's new</ng-container>
                }
              </h2>
              <p class="mt-4 whitespace-pre-line text-fg-2" data-testid="game-release-notes">
                {{ notes }}
              </p>
            </section>
          }
        </div>
        <div>
          @if (!preview) {
            <app-gamelets [gameId]="item.id" />
          }
          @if (opens(item)) {
            <app-game-boards [gameId]="item.id" />
            <app-game-achievements [gameId]="item.id" />
          }
          @let devices = deviceList(item);
          @if (
            devices.length > 0 ||
            item.mobileFriendly ||
            item.releasedAt ||
            item.plays ||
            item.release?.version
          ) {
            <dl class="title-facts" data-testid="game-facts">
              @if (item.plays) {
                <div>
                  <dt i18n>Opens</dt>
                  <dd>{{ formatCount(item.plays) }}</dd>
                </div>
              }
              @if (devices.length > 0) {
                <div>
                  <dt i18n>Controls</dt>
                  <dd>{{ devices.join(', ') }}</dd>
                </div>
              }
              @if (item.mobileFriendly) {
                <div>
                  <dt i18n>Phones</dt>
                  <dd i18n>Works on phones</dd>
                </div>
              }
              @if (item.release?.version; as version) {
                <div>
                  <dt i18n>Version</dt>
                  <dd data-testid="game-version">{{ version }}</dd>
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
              data-testid="game-tags"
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
          }
          <app-support-link [url]="item.supportUrl" [tip]="item.tip" />
          @if (!auth.isAuthenticated() && !item.purchase) {
            <p class="mt-6 text-fg-3" i18n>Sign in to save your progress across devices.</p>
          }
        </div>
        @if (!preview) {
          <div class="wide">
            @if (!item.purchase) {
              <app-discussion
                tabindex="-1"
                class="block max-w-3xl scroll-mt-24"
                [gameId]="item.id"
                [gameTitle]="item.title"
                (countChange)="comments.set($event)"
              />
            }
            <app-similar-games [gameId]="item.id" />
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
export class GameDetailPage {
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  protected readonly still = still;
  protected readonly auth = inject(AuthService);
  private readonly title = inject(PageTitle);
  protected readonly action = actionLabel;
  protected readonly game = signal<GameCard | null>(null);
  /** The game, while its content notes have to be confirmed first. */
  protected readonly notice = computed(() => {
    const game = this.game();
    return game && needsNotice(game) ? game : null;
  });
  protected readonly loading = signal(true);
  /** Why the page can't show the game. */
  protected readonly failure = signal<unknown>(null);
  protected readonly gameId = signal('');
  protected readonly isOffline = isOffline;
  private readonly instance = inject(Instance);
  /** Where the list of games is, or the front page where games aren't listed. */
  protected readonly list = this.instance.listPath('game');
  /** The labels that the first line doesn't have, then the publisher's own words. Null without any. */
  protected readonly tags = (game: GameCard) => {
    const known = this.instance.labels('game');
    const labels = this.instance.lists('game')
      ? known
          .named(labelKeys(game.labels))
          .filter(({ key }) => !known.main?.labels.some((label) => label.key === key))
          .map(({ key, name }) => ({ name, query: { label: key } }))
      : [];
    const categories = this.instance.lists('game')
      ? (game.artifact?.categories ?? []).map((category) => ({
          name: categoryName(category),
          query: { category },
        }))
      : [];
    const all = [
      ...categories,
      ...labels,
      ...(game.tags ?? []).map((tag) => ({ name: tag, query: { q: tag } })),
    ];
    return all.length ? all : null;
  };
  protected continuation: ReturnType<typeof continuationOf> = null;
  protected preview = false;
  protected release: string | null = null;
  /** What comes with playing it is there for whoever may play it. */
  protected readonly opens = (game: GameCard) => !this.preview && !game.purchase;
  protected readonly deviceList = (game: GameCard) =>
    chosenOf(INPUT_DEVICES, game.inputDevices).map((device) => device.label);
  protected readonly opening = opening;
  /** Whether the first screen of a phone has said all of it. */
  protected readonly said = (text: string) => opening(text) === text.trim() || null;
  protected readonly commentsOf = commentsOf;
  protected readonly likesOf = likesOf;
  protected readonly likeWord = ({ liked }: GameCard) =>
    liked ? $localize`Liked` : $localize`Like`;
  protected readonly formatCount = formatCount;
  protected readonly liking = signal(false);
  protected readonly likeError = signal('');
  protected readonly comments = signal<number | null>(null);
  private readonly discussion = viewChild(DiscussionComponent, { read: ElementRef });
  /** Answers about a game the page has left are dropped. */
  private request = 0;

  constructor() {
    colorBar(() => {
      const game = this.game();
      return game && !this.notice() ? (game.color ?? null) : undefined;
    });
    // "More like this" opens another game on this same page, so it follows the address.
    combineLatest([this.route.paramMap, this.route.queryParamMap])
      .pipe(takeUntilDestroyed())
      .subscribe(([params, query]) => {
        this.continuation = continuationOf(query);
        this.preview = query.get('preview') === 'true';
        this.release = this.preview ? query.get('release') : null;
        void this.load(params.get('gameId') ?? '');
      });
    // Somebody else signed in, or nobody is any more: what they bought and liked is another answer.
    let viewer = this.auth.userId();
    effect(() => {
      const now = this.auth.userId();
      if (now === viewer) return;
      viewer = now;
      untracked(() => void this.load(this.gameId()));
    });
  }

  protected showComments(): void {
    this.discussion()?.nativeElement.focus();
  }

  protected async load(id: string): Promise<void> {
    this.comments.set(null);
    const request = ++this.request;
    this.loading.set(true);
    this.failure.set(null);
    this.gameId.set(id);
    this.game.set(null);
    this.likeError.set('');
    this.liking.set(false);
    try {
      const game = await firstValueFrom(
        this.http.get<GameCard>(
          `/api/games/${encodeURIComponent(id)}${this.preview ? '?preview=true' : ''}`,
          inlineErrors()
        )
      );
      if (request !== this.request) return;
      this.game.set(game);
      this.title.set(game.title);
    } catch (error) {
      if (request === this.request) this.failure.set(error);
    } finally {
      if (request === this.request) this.loading.set(false);
    }
  }

  protected async toggleLike(game: GameCard): Promise<void> {
    if (!this.auth.isAuthenticated()) {
      void this.auth.login();
      return;
    }
    if (this.liking()) return;
    const request = this.request;
    this.liking.set(true);
    this.likeError.set('');
    const url = `/api/games/${encodeURIComponent(game.id)}/like`;
    try {
      const like = await firstValueFrom(
        game.liked
          ? this.http.delete<{ liked: boolean; likes: number }>(url, inlineErrors())
          : this.http.put<{ liked: boolean; likes: number }>(url, null, inlineErrors())
      );
      if (request !== this.request) return;
      this.game.update((current) =>
        current?.id === game.id ? { ...current, liked: like.liked, likes: like.likes } : current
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
