import { chapterOf } from '@/core/artifact';
import { NgTemplateOutlet } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import {
  DOCUMENT,
  Component,
  ElementRef,
  Injector,
  OnDestroy,
  OnInit,
  ViewChild,
  afterNextRender,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { LaunchSession } from './launch-session';
import { TitleUnavailableComponent } from '@/shared/components/title-unavailable';
import { DiscussionComponent } from '@/features/discussion/discussion';
import { ConfirmDialogComponent, Dialog, ToastService } from '@jagveerllc/platform/ui';
import { AuthService } from '@jagveerllc/platform/auth';
import { BrowserActions } from '@jagveerllc/platform/measurement';
import { PLAYER_SOUND } from '@/core/preferences';
import { DeviceProgressStore } from '@/core/work/device-progress';
import { type LaunchRequest, LaunchRefused, requestLaunch } from '@/core/work/launch';
import { missingFor } from '@/core/work/needs';
import { ROOM } from '@/core/work/rooms';
import { WorkLibraries } from '@/core/work-libraries';
import { Icon } from '@/shared/components/icon';
import { Instance } from '@/core/instance';
import { BackLink, PageHistory } from '@/core/page-history';
import { AchievementNotice } from './achievement-notice';
import { PlayerCover } from './player-cover';
import { PlayerScreen } from './player-screen';
import { PlayerShare } from './player-share';
import { RoomInvitation } from './room-invitation';
import { SaveBadge } from './save-badge';
import { StartQuestion, type StartQuestionKind } from './start-question';
import { WorkPaused, wayOut } from './work-paused';
import { usesName } from './name-for-works';
import { Preferences } from '@jagveerllc/platform/preferences';
import { PageTitle } from '@jagveerllc/platform/shell';
import { ContentNoticeComponent, FlashingConsent } from './content-notice';
import { WorkPages } from './work-pages';
import { type WorkView, needsNotice, uses, workPath } from './work-view';

@Component({
  selector: 'app-play',
  providers: [LaunchSession, PlayerScreen],
  imports: [
    TitleUnavailableComponent,
    ContentNoticeComponent,
    NgTemplateOutlet,
    BackLink,
    ConfirmDialogComponent,
    Dialog,
    DiscussionComponent,
    AchievementNotice,
    Icon,
    PlayerCover,
    PlayerShare,
    RoomInvitation,
    SaveBadge,
    StartQuestion,
    WorkPaused,
  ],
  host: {
    '(window:beforeunload)': 'beforeUnload($event)',
    '(document:keydown.escape)': 'onEscape()',
    '(document:visibilitychange)': 'seenAgain()',
    '(animate.leave)': 'session.finished.then($event.animationComplete)',
  },
  template: `
    <ng-template #exitButton>
      <button
        type="button"
        class="btn btn-ghost btn-lg"
        data-own-control
        aria-label="Exit fullscreen"
        i18n-aria-label
        (click)="exitFullscreen()"
      >
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" aria-hidden="true">
          <path
            d="M3 8h5V3m8 0v5h5M8 21v-5H3m18 0h-5v5"
            stroke-width="1.8"
            stroke-linecap="round"
            stroke-linejoin="round"
          />
        </svg>
        <span class="player-label" i18n>Exit fullscreen</span>
      </button>
    </ng-template>
    <ng-template #commentsButton>
      @if (ready() && !preview && work()?.public !== false) {
        <button
          type="button"
          class="btn btn-ghost player-comments min-h-11"
          aria-label="Comments"
          i18n-aria-label
          aria-haspopup="dialog"
          (click)="toolsOpen.set(false); commentsOpen.set(true)"
        >
          <svg
            width="18"
            height="18"
            viewBox="0 0 24 24"
            stroke="currentColor"
            fill="none"
            stroke-width="1.8"
            stroke-linecap="round"
            stroke-linejoin="round"
            aria-hidden="true"
          >
            <path
              d="M7 18H5a3 3 0 0 1-3-3V6a3 3 0 0 1 3-3h14a3 3 0 0 1 3 3v9a3 3 0 0 1-3 3h-6l-6 4zM7 8h10M7 13h6"
            />
          </svg>
          <span class="player-label" i18n>Comments</span>
        </button>
      }
    </ng-template>
    <ng-template #heading>
      <div class="player-heading mb-5 flex flex-wrap items-center justify-between gap-x-4">
        <a [appBack]="history.list() ?? list" class="player-link" [attr.aria-label]="backLabel()">
          <app-icon name="left" />
          <span class="player-label">{{ backLabel() }}</span>
        </a>
        <div class="player-title flex flex-wrap items-center gap-x-4">
          <h1 class="player-name said-by-file heavy min-w-0" [attr.lang]="work()?.language">
            <bdi>{{ headline() }}</bdi>
          </h1>
          @if (work()?.remixCredit; as credit) {
            <p class="text-sm wrap-anywhere text-fg-2" i18n>
              Original creator · <bdi>{{ credit }}</bdi>
            </p>
          }
          @if (ready() && saves.used() && (immersive() || !screen.filled())) {
            <app-save-badge [saves]="saves" (startFresh)="confirmFresh.set(true)" />
          }
        </div>
        @if (work(); as item) {
          <div class="player-actions flex flex-wrap items-center gap-2">
            <a
              class="player-link px-1"
              [appBack]="details(item)"
              [queryParams]="preview ? { preview: true, release } : {}"
              aria-label="Artifact details"
              i18n-aria-label
            >
              <svg
                class="player-details-icon"
                viewBox="0 0 24 24"
                width="18"
                height="18"
                fill="none"
                stroke="currentColor"
                stroke-width="1.8"
                aria-hidden="true"
              >
                <circle cx="12" cy="12" r="9" />
                <path d="M12 7v2m0 2v6" />
              </svg>
              <span class="player-label" i18n>Details</span>
            </a>
            @if (immersive() && screen.filled()) {
              <ng-container [ngTemplateOutlet]="exitButton" />
            } @else {
              <button
                type="button"
                class="btn btn-secondary"
                aria-label="Fullscreen"
                i18n-aria-label
                [disabled]="!ready()"
                (click)="enterFullscreen()"
              >
                <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" aria-hidden="true">
                  <path
                    d="M8 3H3v5m13-5h5v5M3 16v5h5m13-5v5h-5"
                    stroke-width="1.8"
                    stroke-linecap="round"
                    stroke-linejoin="round"
                  />
                </svg>
                <span class="player-label" i18n>Fullscreen</span>
              </button>
            }
            <button
              type="button"
              class="btn btn-ghost min-h-11"
              data-testid="sound"
              data-own-control
              aria-label="Sound"
              i18n-aria-label
              [attr.aria-pressed]="sound()"
              (click)="toggleSound()"
            >
              <app-icon [name]="sound() ? 'sound' : 'muted'" [size]="18" />
            </button>
            @if (layout() !== 'any' && !failure() && !screen.filled()) {
              <button
                type="button"
                class="btn btn-ghost player-ratio"
                [attr.aria-label]="frameLabel()"
                [disabled]="!ready()"
                (click)="toggleFrame()"
              >
                @if (framed()) {
                  <ng-container i18n>Fill</ng-container>
                } @else {
                  {{ aspect() }}
                }
              </button>
            }
            @if (immersive() || (!framed() && !screen.filled())) {
              <ng-container [ngTemplateOutlet]="commentsButton" />
            }
            @if (!preview) {
              <app-player-share [work]="item" />
            }
            @if (immersive()) {
              <button type="button" class="btn btn-ghost" (click)="moveTab()">
                @if (tabLeft()) {
                  <ng-container i18n>Move tab right</ng-container>
                } @else {
                  <ng-container i18n>Move tab left</ng-container>
                }
              </button>
            }
          </div>
        }
      </div>
      @if (preview) {
        <p class="player-note mb-4 text-sm text-fg-2" i18n>
          Only editors can open this private preview. Previews share your saves and preferences.
        </p>
      }
      @if (release) {
        <p class="player-note mb-4 text-sm text-fg-2" data-testid="preview-release" i18n>
          You're previewing a version that players may not have yet. They play the live one.
        </p>
      }
      @if (screen.error()) {
        <p class="player-note mb-4 text-sm text-fg-2" role="alert">{{ screen.error() }}</p>
      }
    </ng-template>
    <section
      class="page player-page"
      [attr.data-layout]="layout()"
      [class.player-fit]="!framed() && !failure()"
    >
      @if (!immersive()) {
        <ng-container [ngTemplateOutlet]="heading" />
      }
      @if (failure(); as failure) {
        <app-title-unavailable class="card mb-6" [failure]="failure" [level]="2">
          @if (work(); as item) {
            <a class="btn btn-secondary" [appBack]="details(item)" i18n>Artifact details</a>
          }
        </app-title-unavailable>
      } @else if (question() === 'notice' && notice()) {
        <app-content-notice class="mb-6" [card]="notice()!" [level]="2" (confirmed)="restart()" />
      } @else if (question(); as kind) {
        <app-start-question
          class="mb-6"
          [kind]="$any(kind)"
          [work]="work()!"
          [missing]="missing()"
          (answered)="goOn()"
        />
      }
      <div
        #playerSurface
        class="work-player relative overflow-hidden rounded-xl bg-surface"
        [class.work-player-maximized]="screen.maximized()"
        [class.work-player-immersive]="immersive()"
        [class.hidden]="!!failure() || !!question()"
        [attr.aria-busy]="waiting()"
      >
        @if (immersive()) {
          @let status = saves.status();
          <button
            type="button"
            class="player-tab"
            data-own-control
            [class.tab-left]="tabLeft()"
            [attr.aria-label]="saves.used() ? controlsLabel + ', ' + status.label : controlsLabel"
            aria-haspopup="dialog"
            [attr.aria-expanded]="toolsOpen()"
            [attr.title]="saves.used() ? controlsLabel + ', ' + status.detail : controlsLabel"
            (click)="toolsOpen.set(true)"
          >
            <svg
              viewBox="0 0 16 16"
              width="16"
              height="16"
              fill="none"
              stroke="currentColor"
              stroke-width="2"
              stroke-linecap="round"
              stroke-linejoin="round"
              aria-hidden="true"
            >
              <path d="M10 3 5 8l5 5" />
            </svg>
            @if (status.warning) {
              <span class="font-bold" aria-hidden="true">!</span>
              <span class="player-tab-warning" aria-hidden="true">{{ status.label }}</span>
            } @else if (status.savedAt) {
              <svg
                viewBox="0 0 16 16"
                width="14"
                height="14"
                fill="none"
                stroke="currentColor"
                stroke-width="2"
                stroke-linecap="round"
                stroke-linejoin="round"
                class="text-success-fg"
                aria-hidden="true"
              >
                <path d="m3 8 3 3 7-7" />
              </svg>
            } @else if (saves.unconfirmed()) {
              <span aria-hidden="true">…</span>
            }
          </button>
          @if (toolsOpen()) {
            <app-dialog
              class="player-tools"
              heading="Ayrport controls"
              i18n-heading
              (closed)="closeTools()"
            >
              <div class="dialog-body">
                <ng-container [ngTemplateOutlet]="heading" />
                @if (saves.used()) {
                  <p class="text-sm text-fg-2">{{ status.detail }}</p>
                }
              </div>
            </app-dialog>
          } @else if (saves.used()) {
            <span class="sr-only" aria-live="polite" aria-atomic="true">{{
              saves.announcement()
            }}</span>
          }
        } @else if (screen.filled()) {
          <div
            class="player-toolbar flex shrink-0 items-center justify-between gap-3 bg-surface px-2"
          >
            <span class="truncate pl-2 font-bold" [attr.lang]="work()?.language">{{
              work()?.title
            }}</span>
            @if (saves.used()) {
              <app-save-badge [saves]="saves" (startFresh)="confirmFresh.set(true)" />
            }
            <ng-container [ngTemplateOutlet]="commentsButton" />
            <ng-container [ngTemplateOutlet]="exitButton" />
          </div>
        }
        <app-player-cover
          [work]="work()"
          [covering]="waiting()"
          [progress]="progress()"
          (uncovered)="isReady()"
        />
        @if (paused()) {
          <app-work-paused class="player-paused z-10" (resumed)="resume()" />
        }
        @if (commentsOpen() && work(); as item) {
          <app-dialog
            heading="Comments on {{ item.title }}"
            i18n-heading
            (closed)="closeComments()"
          >
            <div class="dialog-body overscroll-contain" tabindex="-1" autofocus>
              <app-discussion [workId]="item.id" [workTitle]="item.title" />
            </div>
          </app-dialog>
        }
        @if (inviting(); as url) {
          <app-room-invitation [title]="work()!.title" [url]="url" (closed)="closeInvitation()" />
        }
        @if (session.leaveDecision(); as decide) {
          <app-confirm-dialog
            title="Leave before saving?"
            i18n-title
            message="Your latest progress hasn't been saved. If you leave now, you may lose it."
            i18n-message
            confirmLabel="Leave artifact"
            i18n-confirmLabel
            cancelLabel="Stay"
            i18n-cancelLabel
            (confirmed)="decide(true)"
            (cancelled)="decide(false)"
          />
        } @else if (confirmFresh()) {
          <app-confirm-dialog
            title="Start fresh?"
            i18n-title
            message="This deletes the progress saved on this device, for everyone who plays in this browser, and starts the artifact again."
            i18n-message
            confirmLabel="Start fresh"
            i18n-confirmLabel
            (confirmed)="startFresh()"
            (cancelled)="confirmFresh.set(false)"
          />
        }
        <!-- Let engines focus their own canvas during startup. An inert iframe blocks that
             initialization, leaving keyboard input on the work's body even after ready. A hidden
             one belongs to a process in the background, which phones give next to no time.
             Its rights are those of the format's player (SANDBOX and RIGHTS in core/work/launch.ts). -->
        <iframe
          #workFrame
          data-testid="work-frame"
          [title]="headline()"
          class="work-frame absolute inset-0 block h-full w-full border-0"
          [attr.lang]="work()?.language"
          [class.work-starting]="waiting()"
          [attr.tabindex]="waiting() ? -1 : null"
          [class.pointer-events-none]="waiting()"
          [inert]="paused()"
          [attr.aria-describedby]="immersive() ? null : 'way-out'"
          sandbox="allow-scripts allow-same-origin allow-forms allow-pointer-lock"
          allow="autoplay *; fullscreen *; gamepad *; picture-in-picture 'none'"
          referrerpolicy="no-referrer"
        ></iframe>
        <app-achievement-notice [language]="work()?.language" />
      </div>
      @if (ready() && !immersive()) {
        <p id="way-out" class="player-note mt-4 text-sm text-fg-3 pointer-coarse:sr-only">
          {{ wayOut }}
        </p>
      }
      @if (ready() && session.keeps() && !auth.isAuthenticated() && !immersive()) {
        <p class="player-note player-guest mt-4 text-sm text-fg-3" i18n>
          Your progress stays in this browser, which may delete it some day. Sign in to keep it in
          your account.
        </p>
      }
    </section>
  `,
})
export class PlayPage implements OnInit, OnDestroy {
  @ViewChild('workFrame') private frame?: ElementRef<HTMLIFrameElement>;
  @ViewChild('playerSurface') private playerSurface?: ElementRef<HTMLDivElement>;
  private readonly achievements = viewChild.required(AchievementNotice);
  private readonly http = inject(HttpClient);
  private readonly pages = inject(WorkPages);
  private readonly libraries = inject(WorkLibraries);
  private readonly consent = inject(FlashingConsent);
  private readonly device = inject(DeviceProgressStore);
  private readonly preferences = inject(Preferences);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  protected readonly history = inject(PageHistory);
  private readonly chapter = chapterOf(this.route.snapshot.queryParamMap);
  protected readonly preview = this.route.snapshot.queryParamMap.get('preview') === 'true';
  /** The release an editor chose to preview (the studio's Preview on a release); players always get the active one. */
  protected readonly release = this.preview
    ? this.route.snapshot.queryParamMap.get('release')
    : null;
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly browserActions = inject(BrowserActions);
  protected readonly auth = inject(AuthService);
  private readonly title = inject(PageTitle);
  protected readonly work = signal<WorkView | null>(null);
  /** The shape that the work is made for. Without one it gets all the room there is. */
  protected readonly layout = computed(() => this.work()?.layout ?? 'any');
  /** A phone can switch between a responsive viewport and the original frame without relaunching. */
  protected readonly framed = signal(false);
  protected readonly aspect = computed(() => (this.layout() === 'tall' ? '9:16' : '16:9'));
  protected readonly sound = this.preferences.value(PLAYER_SOUND);

  // Track the input device as well as the viewport so rotating a phone or tablet
  // never briefly restores the desktop frame. The work iframe itself stays mounted.
  private readonly phoneQuery = this.document.defaultView?.matchMedia?.(
    '(max-width: 48rem), (max-height: 35rem) and (orientation: landscape), (pointer: coarse) and (hover: none)'
  );
  private readonly phone = signal(this.phoneQuery?.matches ?? false);
  private readonly onPhoneChange = (event: MediaQueryListEvent) => {
    this.phone.set(event.matches);
    this.toolsOpen.set(false);
  };
  protected readonly immersive = computed(
    () => this.phone() && this.ready() && (!this.framed() || this.screen.filled())
  );
  protected readonly toolsOpen = signal(false);
  protected readonly commentsOpen = signal(false);
  /** The room of the invitation link this page was opened with, for the work to join. */
  private room = this.route.snapshot.queryParamMap.get('room')?.match(ROOM)?.[0] ?? null;
  /** What the person has to know or answer before anything of the work runs. */
  protected readonly question = signal<'notice' | StartQuestionKind | null>(null);
  /** The questions that this person has answered here. */
  private readonly answers = new Set<StartQuestionKind>();
  protected readonly missing = signal<readonly string[]>([]);
  protected readonly notice = computed(() => {
    const work = this.work();
    return work && { ...work, accessibility: work.file?.accessibility };
  });
  /** The link into the room the work is inviting a friend to. */
  protected readonly inviting = signal<string | null>(null);
  protected readonly tabLeft = signal(false);
  /** Where the list of works is, or the front page where works aren't listed. */
  protected readonly list = inject(Instance).listPath;
  protected readonly backLabel = computed(() =>
    this.history.list() || this.list === '/' ? $localize`Back` : $localize`All artifacts`
  );
  protected readonly headline = computed(
    () =>
      this.work()?.title || (this.failure() ? $localize`Artifact` : $localize`Loading artifact…`)
  );
  protected readonly frameLabel = computed(() =>
    this.framed()
      ? $localize`Fill the player`
      : $localize`Use original ${this.aspect()}:shape: frame`
  );
  protected readonly controlsLabel = $localize`Ayrport controls`;

  /** Shows the link into a room, unless the player has something else open. A preview has rooms of its own. */
  private invite(room: string): boolean {
    if (!this.ready() || this.paused() || this.dialogOpen()) return false;
    const work = this.work()!;
    const query = new URLSearchParams({
      ...(this.preview && { preview: 'true' }),
      ...(this.release && { release: this.release }),
      room,
    });
    const page = this.preview ? `/artifacts/${encodeURIComponent(work.id)}` : workPath(work);
    this.inviting.set(`${page}/open?${query}`);
    return true;
  }

  protected closeInvitation(): void {
    this.inviting.set(null);
    afterNextRender(() => this.focusWork(), { injector: this.injector });
  }

  /** The person has answered, and the work can start. */
  protected goOn(): void {
    const kind = this.question();
    if (kind === 'room') this.room = null;
    else if (kind && kind !== 'notice') this.answers.add(kind);
    void this.start();
  }

  /** Loads the work anew: the server now knows of the person's yes. */
  protected restart(): void {
    this.question.set(null);
    void this.launch();
  }

  protected details(work: WorkView): string | string[] {
    return this.preview ? ['/artifacts', work.id] : workPath(work);
  }

  protected toggleSound(): void {
    void this.preferences.set(PLAYER_SOUND, !this.sound());
    if (!this.toolsOpen()) this.focusWork();
  }

  protected closeComments(): void {
    this.commentsOpen.set(false);
    afterNextRender(() => this.focusWork(), { injector: this.injector });
  }

  protected closeTools(): void {
    this.toolsOpen.set(false);
    // The dialog first releases the frame from its focus trap.
    afterNextRender(() => this.focusWork(), { injector: this.injector });
  }

  protected moveTab(): void {
    this.tabLeft.update((left) => !left);
    this.closeTools();
  }

  protected onEscape(): void {
    if (this.session.leaveDecision() || this.confirmFresh()) return;
    if (this.inviting()) this.closeInvitation();
    else if (this.commentsOpen()) this.closeComments();
    else if (this.toolsOpen()) this.closeTools();
    else if (this.screen.maximized()) void this.screen.leave();
  }

  protected toggleFrame(): void {
    if (this.toolsOpen()) this.closeTools();
    this.framed.update((framed) => !framed);
    this.focusWork();
  }

  /** The work hasn't said that it is ready, or loads again. */
  protected readonly waiting = signal(true);
  protected readonly progress = signal<number | null>(null);
  /** The person can use the work. */
  protected readonly ready = signal(false);
  /** The work waits for the person, who was elsewhere. */
  protected readonly paused = signal(false);
  protected readonly wayOut = wayOut();
  /** Why there is nothing to play: the failed request, or words of the page's own. */
  protected readonly failure = signal<unknown>(null);
  protected readonly screen = inject(PlayerScreen);
  // Keys go to the work after a change of size too, not to the page.
  private readonly refocus = effect(() => {
    this.screen.filled();
    untracked(() => this.focusWork());
  });
  protected readonly session = inject(LaunchSession);
  protected readonly saves = this.session.saves;
  protected readonly confirmFresh = signal(false);
  private readonly toast = inject(ToastService);
  private readonly launchOwner = signal<string | null | undefined>(undefined);
  private destroyed = false;
  private readonly stopOnAccountChange = effect(() => {
    const owner = this.launchOwner();
    if (owner !== undefined && this.session.owner() !== owner) {
      this.session.leaveDecision()?.(true);
      this.commentsOpen.set(false);
      this.inviting.set(null);
      this.confirmFresh.set(false);
      void this.screen.leave();
      this.endPlay();
      this.failure.set(
        this.auth.isAuthenticated()
          ? $localize`Your account changed. Open the artifact again.`
          : $localize`Your sign-in session ended. Open the artifact again after signing in.`
      );
    }
  });

  private readonly dialogOpen = computed(
    () =>
      this.toolsOpen() ||
      this.commentsOpen() ||
      this.confirmFresh() ||
      !!this.inviting() ||
      !!this.session.leaveDecision()
  );
  /** Whatever lies over the work stops it. */
  private readonly coverWork = effect(() => {
    const covered = this.paused() || this.dialogOpen();
    untracked(() => this.session.cover(covered));
  });
  private readonly passSound = effect(() => this.session.sound(this.sound()));

  /** Deletes the progress in this browser and opens the work again from the beginning. */
  protected async startFresh(): Promise<void> {
    const item = this.work();
    this.confirmFresh.set(false);
    if (!item) return;
    // A running work would save its progress again, so its frame closes first.
    this.endPlay();
    try {
      await this.device.delete(item.id);
    } catch {
      this.toast.error($localize`This browser didn't delete the progress.`);
    }
    if (!this.destroyed) await this.start();
  }

  private endPlay(): void {
    this.launchOwner.set(undefined);
    this.session.close(this.frame?.nativeElement);
    this.ready.set(false);
    this.paused.set(false);
    this.waiting.set(true);
    this.progress.set(null);
  }

  protected beforeUnload(event: BeforeUnloadEvent): void {
    if (this.ready() && this.saves.unconfirmed()) event.preventDefault();
  }

  /** Also handles browser Back. */
  canLeave(): true | Observable<boolean> {
    return this.session.canLeave(this.ready);
  }

  /**
   * A work can keep every key for itself. Who goes to another tab and comes back, or presses Escape in the full screen,
   * finds the work paused and the focus on a button of the page (the format's rule ACC-7).
   */
  protected seenAgain(): void {
    if (this.document.hidden) {
      // Music for a locked screen, say, plays on out of sight.
      if (!uses(this.work()?.file, 'background-sound')) this.pause();
    } else if (!this.paused() && this.document.activeElement === this.frame?.nativeElement)
      this.takeFocus();
  }

  private pause(): void {
    if (this.ready() && !this.waiting() && !this.dialogOpen()) this.paused.set(true);
  }

  private takeFocus(): void {
    // While it loads, nothing of the page's takes the focus for good: the work gets it once it is ready.
    if (this.waiting()) return this.frame?.nativeElement.blur();
    const own = '[data-own-control]';
    const surface = this.playerSurface?.nativeElement;
    const control = surface?.querySelector<HTMLElement>(own) ?? this.document.querySelector(own);
    (control as HTMLElement | null)?.focus({ preventScroll: true });
  }

  protected resume(): void {
    this.paused.set(false);
    // Firefox notices a moment later that the frame isn't inert any more.
    afterNextRender(() => setTimeout(() => this.focusWork()), { injector: this.injector });
  }

  ngOnInit(): void {
    this.screen.escaped = () => this.pause();
    this.phoneQuery?.addEventListener('change', this.onPhoneChange);
    void this.launch();
  }

  ngOnDestroy(): void {
    this.phoneQuery?.removeEventListener('change', this.onPhoneChange);
    this.destroyed = true;
  }

  protected async enterFullscreen(): Promise<void> {
    if (this.toolsOpen()) this.closeTools();
    const surface = this.playerSurface?.nativeElement;
    if (surface && this.ready())
      await this.screen.enter(surface, () => !this.destroyed && this.ready());
  }

  protected exitFullscreen(): void {
    if (this.toolsOpen()) this.closeTools();
    void this.screen.leave();
  }

  /**
   * Keyboard input goes to the work: arrow keys and space would otherwise scroll this page until the player clicks
   * into the frame. Only when nothing else on the page has focus, or after one of the player's own buttons. After a
   * navigation the app's layout has put it on <main>, which nobody chose.
   */
  private focusWork(force = true): void {
    const frame = this.frame?.nativeElement;
    if (!frame || !this.ready() || this.paused() || this.commentsOpen() || this.inviting()) return;
    if (this.destroyed) return;
    const active = this.document.activeElement;
    // Re-focusing an already active frame can clear the engine's inner keyboard target.
    if (active === frame || (!force && active && !active.matches('body, main'))) return;
    frame.focus({ preventScroll: true });
  }

  /** The work is there, or the person wants to look although it never said so. */
  protected isReady(): void {
    if (this.destroyed) return;
    this.ready.set(true);
    this.waiting.set(false);
    this.progress.set(null);
    // Browsers ignore focus() while the frame can't have it, and Firefox notices a moment later that it can.
    setTimeout(() => this.focusWork(false));
  }

  private async launch(): Promise<void> {
    try {
      const work = await this.pages.load(this.route.snapshot.paramMap, { test: this.preview });
      if (this.destroyed) return;
      this.libraries.opens(work.file);
      this.title.set(work.title);
      this.work.set(work);
      if (work.purchase) {
        void this.router.navigate([workPath(work)], {
          replaceUrl: true,
          ...(this.chapter ? { queryParams: { chapter: this.chapter } } : {}),
        });
        return;
      }
    } catch (error) {
      return this.fail(error);
    }
    await this.start();
  }

  /** What this work waits for, before anything of it runs. */
  private ask(work: WorkView): 'notice' | StartQuestionKind | null {
    const { id, file } = work;
    const accessibility = file?.accessibility;
    if (needsNotice(work) || this.consent.asks({ id, accessibility })) return 'notice';
    const signedIn = this.auth.isAuthenticated();
    const { missing, members } = missingFor(file?.requires, { signedIn });
    this.missing.set(missing);
    if (missing.length) return 'missing';
    if (this.room && !signedIn) return 'room';
    if (members) return 'members';
    if (
      signedIn &&
      usesName(work) &&
      (work.showsName ?? null) === null &&
      !this.answers.has('name')
    )
      return 'name';
    return null;
  }

  private async start(): Promise<void> {
    const work = this.work()!;
    this.question.set(this.ask(work));
    if (this.question()) return;
    this.waiting.set(true);
    try {
      await this.session.settled(work.id);
      if (!this.preview) await this.session.offerDeviceProgress(work, () => !this.destroyed);
      // The way in works once and not for long. A phone that slept meanwhile gets another one.
      await this.open(work).catch((error: unknown) => {
        if (!(error instanceof LaunchRefused) || this.destroyed) throw error;
        return this.open(work);
      });
    } catch (error) {
      this.fail(error);
    }
  }

  private async open(work: WorkView): Promise<void> {
    if (this.destroyed) return;
    const owner = this.session.owner();
    const request: LaunchRequest = {
      ...(this.chapter && { chapter: this.chapter }),
      ...(this.preview && { test: true }),
      ...(this.release && { release: this.release }),
    };
    const launch = await firstValueFrom(requestLaunch(this.http, work.id, request));
    const frame = this.frame?.nativeElement;
    if (this.destroyed || !frame) return;
    this.launchOwner.set(owner);
    const opened = await this.session.open(launch, {
      frame,
      workId: work.id,
      path: workPath(work),
      name: work.title,
      owner,
      test: this.preview,
      current: () => !this.destroyed,
      events: {
        loading: (progress) => {
          this.waiting.set(true);
          this.progress.set(progress);
        },
        ready: () => this.isReady(),
        unlocked: (achievement) => this.achievements().show(achievement),
        invitation: () => this.room,
        invite: (room) => this.invite(room),
      },
    });
    if (opened && !this.preview && work.action === 'play')
      this.browserActions.count('work_started');
  }

  private fail(error: unknown): void {
    if (this.destroyed) return;
    console.error('[Player] The work didn’t start', error);
    this.endPlay();
    this.failure.set(error);
  }
}
