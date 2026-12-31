import { continuationOf } from '@/core/artifact';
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
import { firstValueFrom, Observable } from 'rxjs';
import { LaunchSession } from './launch-session';
import { TitleUnavailableComponent } from '@/shared/components/title-unavailable';
import { DiscussionComponent } from '@/features/discussion/discussion';
import { ConfirmDialogComponent, Dialog, ToastService } from '@jagveerllc/platform/ui';
import { inlineErrors } from '@jagveerllc/platform/http';
import { AuthService } from '@jagveerllc/platform/auth';
import { BrowserActions } from '@jagveerllc/platform/measurement';
import { AUTOSAVE, AutosaveStore } from '@/core/autosave-store';
import { ROOM } from '@/core/game-services-bridge';
import { Icon } from '@/shared/components/icon';
import { Instance } from '@/core/instance';
import { BackLink, PageHistory } from '@/core/page-history';
import { AchievementNotice } from './achievement-notice';
import { PlayerCover } from './player-cover';
import { PlayerScreen } from './player-screen';
import { PlayerShare } from './player-share';
import { RoomInvitation } from './room-invitation';
import { SaveBadge } from './save-badge';
import { PageTitle } from '@jagveerllc/platform/shell';
import type { LaunchResponse } from '@/core/player-bridge';
import { ContentNoticeComponent } from './content-notice';
import { DISPLAY_MODES, type GameCard, needsNotice } from './game-card';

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
  ],
  host: {
    '(window:beforeunload)': 'beforeUnload($event)',
    '(document:keydown.escape)': 'onEscape()',
    '(animate.leave)': 'session.finished.then($event.animationComplete)',
  },
  template: `
    <ng-template #exitButton>
      <button
        type="button"
        class="btn btn-ghost btn-lg"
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
      @if (ready() && !preview) {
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
          <h1 class="player-name heavy min-w-0">{{ headline() }}</h1>
          @if (game()?.remixCredit; as credit) {
            <p class="text-sm wrap-anywhere text-fg-2" i18n>
              Original creator · <bdi>{{ credit }}</bdi>
            </p>
          }
          @if (ready() && (immersive() || !screen.filled())) {
            <app-save-badge [saves]="saves" (startFresh)="confirmFresh.set(true)" />
          }
        </div>
        @if (game(); as item) {
          <div class="player-actions flex flex-wrap items-center gap-2">
            <a
              class="player-link px-1"
              [appBack]="['/artifacts', item.id]"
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
            @if (displayMode() !== 'fill' && !failure() && !screen.filled()) {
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
              <app-player-share [game]="item" />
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
      [attr.data-display]="displayMode()"
      [class.player-fit]="!framed() && !failure()"
    >
      @if (!immersive()) {
        <ng-container [ngTemplateOutlet]="heading" />
      }
      @if (failure(); as failure) {
        <app-title-unavailable class="card mb-6" [failure]="failure" [level]="2">
          <a class="btn btn-secondary" [appBack]="['/artifacts', gameId]" i18n>Artifact details</a>
        </app-title-unavailable>
      } @else if (notice(); as card) {
        <app-content-notice class="mb-6" [card]="card" [level]="2" (confirmed)="confirmed()" />
      } @else if (joining()) {
        <div class="card mb-6" data-testid="room-sign-in">
          <h2 class="section-title" i18n>You're invited to play together</h2>
          <p class="mt-2 text-fg-2" i18n>Sign in to join your friend's room.</p>
          <div class="mt-5 flex flex-wrap gap-3">
            <button type="button" class="btn btn-primary" (click)="auth.login()" i18n>
              Sign in
            </button>
            <button type="button" class="btn btn-secondary" (click)="playAlone()" i18n>
              Play without joining
            </button>
          </div>
        </div>
      }
      <div
        #playerSurface
        class="game-player relative overflow-hidden rounded-xl bg-surface"
        [class.game-player-maximized]="screen.maximized()"
        [class.game-player-immersive]="immersive()"
        [class.hidden]="!!failure() || !!notice() || joining()"
        [attr.aria-busy]="loading()"
      >
        @if (immersive()) {
          @let status = saves.status();
          <button
            type="button"
            class="player-tab"
            [class.tab-left]="tabLeft()"
            [attr.aria-label]="controlsLabel + ', ' + status.label"
            aria-haspopup="dialog"
            [attr.aria-expanded]="toolsOpen()"
            [attr.title]="controlsLabel + ', ' + status.detail"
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
            } @else if (status.updatedAt) {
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
                <p class="text-sm text-fg-2">{{ status.detail }}</p>
              </div>
            </app-dialog>
          } @else {
            <span class="sr-only" aria-live="polite" aria-atomic="true">{{
              saves.announcement()
            }}</span>
          }
        } @else if (screen.filled()) {
          <div
            class="player-toolbar flex shrink-0 items-center justify-between gap-3 bg-surface px-2"
          >
            <span class="truncate pl-2 font-bold">{{ game()?.title }}</span>
            <app-save-badge [saves]="saves" (startFresh)="confirmFresh.set(true)" />
            <ng-container [ngTemplateOutlet]="commentsButton" />
            <ng-container [ngTemplateOutlet]="exitButton" />
          </div>
        }
        <app-player-cover
          #cover
          [game]="game()"
          [loading]="loading()"
          [ready]="ready()"
          (uncovered)="uncovered()"
        />
        @if (commentsOpen() && game(); as item) {
          <app-dialog
            heading="Comments on {{ item.title }}"
            i18n-heading
            (closed)="closeComments()"
          >
            <div class="dialog-body overscroll-contain" tabindex="-1" autofocus>
              <app-discussion [gameId]="item.id" [gameTitle]="item.title" />
            </div>
          </app-dialog>
        }
        @if (inviting(); as url) {
          <app-room-invitation [title]="game()!.title" [url]="url" (closed)="closeInvitation()" />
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
             initialization, leaving keyboard input on the game's body even after ready. A hidden
             one belongs to a process in the background, which phones give next to no time. -->
        <iframe
          #gameFrame
          data-testid="game-frame"
          [title]="headline()"
          class="absolute inset-0 block h-full w-full border-0 bg-canvas scheme-dark"
          [class.opacity-0]="!ready()"
          [attr.tabindex]="!ready() || cover.showingArtwork() ? -1 : null"
          [class.pointer-events-none]="!ready() || cover.showingArtwork()"
          (load)="onFrameLoad()"
          sandbox="allow-scripts allow-same-origin allow-pointer-lock"
          allow="fullscreen; gamepad; autoplay"
          allowfullscreen
          referrerpolicy="no-referrer"
        ></iframe>
        <app-achievement-notice />
      </div>
      @if (ready() && !auth.isAuthenticated() && !immersive()) {
        <p class="player-note player-guest mt-4 text-sm text-fg-3" i18n>
          Your progress stays on this device. Sign in to keep it in your account.
        </p>
      }
    </section>
  `,
})
export class PlayPage implements OnInit, OnDestroy {
  @ViewChild('gameFrame') private frame?: ElementRef<HTMLIFrameElement>;
  @ViewChild('playerSurface') private playerSurface?: ElementRef<HTMLDivElement>;
  private readonly cover = viewChild.required(PlayerCover);
  private readonly achievements = viewChild.required(AchievementNotice);
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  protected readonly history = inject(PageHistory);
  private readonly continuation = continuationOf(this.route.snapshot.queryParamMap);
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
  protected readonly game = signal<GameCard | null>(null);
  /** The publisher's display setting; anything this page doesn't know is widescreen. */
  protected readonly displayMode = computed(() => {
    const mode = this.game()?.displayMode;
    return DISPLAY_MODES.some((known) => known.key === mode) ? mode : 'wide';
  });
  /** A phone can switch between a responsive viewport and the original frame without relaunching. */
  protected readonly framed = signal(false);
  protected readonly aspect = computed(() => {
    switch (this.displayMode()) {
      case 'portrait':
        return '9:16';
      case 'standard':
        return '4:3';
      default:
        return '16:9';
    }
  });

  // Track the input device as well as the viewport so rotating a phone or tablet
  // never briefly restores the desktop frame. The game iframe itself stays mounted.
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
  /** The room of the invitation link this page was opened with, for the game to join. */
  private room = this.route.snapshot.queryParamMap.get('room')?.match(ROOM)?.[0] ?? null;
  /** Rooms need an account, so a guest who follows an invitation chooses before the game starts. */
  protected readonly joining = signal(false);
  /** The link into the room the game is inviting a friend to. */
  protected readonly inviting = signal<string | null>(null);
  protected readonly tabLeft = signal(false);
  /** Where the list of games is, or the front page where games aren't listed. */
  protected readonly list = inject(Instance).listPath('game');
  protected readonly backLabel = computed(() =>
    this.history.list() || this.list === '/' ? $localize`Back` : $localize`All artifacts`
  );
  protected readonly headline = computed(
    () =>
      (this.game() ?? this.notice())?.title ||
      (this.failure() ? $localize`Artifact` : $localize`Loading artifact…`)
  );
  protected readonly frameLabel = computed(() =>
    this.framed()
      ? $localize`Fill the player`
      : $localize`Use original ${this.aspect()}:shape: frame`
  );
  protected readonly controlsLabel = $localize`Ayrport controls`;

  /** Shows the link into a room, unless the player has something else open. A preview has rooms of its own. */
  private invite(room: string): boolean {
    if (
      !this.ready() ||
      this.inviting() ||
      this.commentsOpen() ||
      this.toolsOpen() ||
      this.confirmFresh() ||
      this.session.leaveDecision()
    )
      return false;
    const query = this.launchQuery();
    this.inviting.set(`/artifacts/${this.gameId}/open${query ? query + '&' : '?'}room=${room}`);
    return true;
  }

  protected closeInvitation(): void {
    this.inviting.set(null);
    afterNextRender(() => this.focusGame(), { injector: this.injector });
  }

  protected playAlone(): void {
    this.room = null;
    this.joining.set(false);
    this.loading.set(true);
    void this.launch();
  }

  protected closeComments(): void {
    this.commentsOpen.set(false);
    afterNextRender(() => this.focusGame(), { injector: this.injector });
  }

  protected closeTools(): void {
    this.toolsOpen.set(false);
    // The dialog first releases the frame from its focus trap.
    afterNextRender(() => this.focusGame(), { injector: this.injector });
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
    this.focusGame();
  }

  protected readonly loading = signal(true);
  protected readonly ready = signal(false);
  protected readonly gameId = this.route.snapshot.paramMap.get('gameId') ?? '';
  /** Why there is nothing to play: the failed request, or words of the page's own. */
  protected readonly failure = signal<unknown>(null);
  /** The game's name and content notes, while those have to be confirmed first. */
  protected readonly notice = signal<GameCard | null>(null);
  protected readonly screen = inject(PlayerScreen);
  // Keys go to the game after a change of size too, not to the page.
  private readonly refocus = effect(() => {
    this.screen.filled();
    untracked(() => this.focusGame());
  });
  protected readonly session = inject(LaunchSession);
  protected readonly saves = this.session.saves;
  protected readonly confirmFresh = signal(false);
  private readonly toast = inject(ToastService);
  private readonly launchOwner = signal<string | null | undefined>(undefined);
  private launchStarted = false;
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
      this.loading.set(false);
      this.failure.set(
        this.auth.isAuthenticated()
          ? $localize`Your account changed. Open the artifact again.`
          : $localize`Your sign-in session ended. Open the artifact again after signing in.`
      );
    }
  });

  /** Deletes the guest progress on this device and opens the game again from the beginning. */
  protected async startFresh(): Promise<void> {
    const item = this.game();
    const revision = this.saves.deviceRevision();
    this.confirmFresh.set(false);
    if (!item || !revision) return;
    // A running game would save its progress again, so its frame closes first.
    this.endPlay();
    this.loading.set(true);
    try {
      await AutosaveStore.forGuest(item.id)?.guestRequest('deleteSave', {
        slot: AUTOSAVE,
        expectedRevision: revision,
      });
    } catch {
      this.toast.error($localize`This progress changed in another tab, so it was kept.`);
    }
    if (!this.destroyed) await this.launch();
  }

  protected confirmed(): void {
    this.notice.set(null);
    this.loading.set(true);
    void this.launch();
  }

  private endPlay(): void {
    this.launchOwner.set(undefined);
    this.session.close(this.frame?.nativeElement);
    this.launchStarted = false;
    this.ready.set(false);
    this.cover().setProgress(null);
  }

  protected beforeUnload(event: BeforeUnloadEvent): void {
    if (this.ready() && this.saves.unconfirmed()) event.preventDefault();
  }

  /** Blur gives the game a chance to send the latest checkpoint. Also handles browser Back. */
  canLeave(): true | Observable<boolean> {
    return this.session.canLeave(this.ready, (waiting) => {
      if (waiting) this.frame?.nativeElement.blur();
    });
  }

  ngOnInit(): void {
    this.phoneQuery?.addEventListener('change', this.onPhoneChange);
    void this.launch();
  }

  ngOnDestroy(): void {
    this.phoneQuery?.removeEventListener('change', this.onPhoneChange);
    this.destroyed = true;
  }

  /** A focused button of the cover disappears on the next render. */
  protected uncovered(): void {
    if (!this.destroyed) afterNextRender(() => this.focusGame(false), { injector: this.injector });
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
   * Keyboard input goes to the game: arrow keys and space would otherwise scroll this page until the player clicks
   * into the frame. Only when nothing else on the page has focus, or after one of the player's own buttons. After a
   * navigation the app's layout has put it on <main>, which nobody chose.
   */
  private focusGame(force = true): void {
    const frame = this.frame?.nativeElement;
    if (!frame || !this.ready() || this.commentsOpen() || this.inviting() || this.destroyed) return;
    const active = this.document.activeElement;
    // Re-focusing an already active frame can clear the engine's inner keyboard target.
    if (active === frame || (!force && active && !active.matches('body, main'))) return;
    frame.focus({ preventScroll: true });
  }

  protected onFrameLoad(): void {
    // The initial about:blank document can finish loading after the launch request.
    // Cross-origin game documents have no accessible contentDocument.
    if (
      this.destroyed ||
      !this.launchStarted ||
      this.failure() ||
      this.frame?.nativeElement.contentDocument?.URL === 'about:blank'
    )
      return;
    this.ready.set(true);
    this.loading.set(false);
    // Browsers ignore focus() while the frame is still visibility:hidden.
    afterNextRender(() => this.focusGame(false), { injector: this.injector });
  }

  private async launch(): Promise<void> {
    const url = `/api/games/${encodeURIComponent(this.gameId)}`;
    try {
      const game = await firstValueFrom(
        this.http.get<GameCard>(url + (this.preview ? '?preview=true' : ''), inlineErrors())
      );
      if (this.destroyed) return;
      this.title.set(game.title);
      if (needsNotice(game)) {
        this.notice.set(game);
        this.loading.set(false);
        return;
      }
      if (game.purchase) {
        void this.router.navigate(['/artifacts', game.id], {
          replaceUrl: true,
          ...(this.continuation ? { queryParams: this.continuation } : {}),
        });
        return;
      }
      this.game.set(game);
      if (this.room && !this.auth.isAuthenticated()) {
        this.joining.set(true);
        this.loading.set(false);
        return;
      }
      await this.session.settled(game.id);
      if (!this.preview) await this.session.offerDeviceSave(game, () => !this.destroyed);
      if (this.destroyed) return;
      const owner = this.session.owner();
      const launch = await firstValueFrom(
        this.http.post<LaunchResponse>(`${url}/launch${this.launchQuery()}`, {}, inlineErrors())
      );
      if (this.destroyed) return;
      const frame = this.frame?.nativeElement;
      if (!frame) throw new Error('The player frame is unavailable.');
      this.session.open(launch, {
        frame,
        gameId: game.id,
        name: game.title,
        owner,
        preview: this.preview,
        current: () => !this.destroyed,
        events: {
          redeemed: () => {
            if (!this.destroyed && !this.preview && game.artifact?.action === 'play')
              this.browserActions.count('game_started');
          },
          loadingProgress: (fraction) => this.cover().setProgress(fraction),
          ready: () => this.cover().setProgress(null),
          achievementUnlocked: (achievement) => this.achievements().show(achievement),
          invitation: () => this.room,
          inviteToRoom: (room) => this.invite(room),
        },
      });
      this.launchOwner.set(owner);
      this.launchStarted = true;
    } catch (error) {
      console.error('[Player] Could not launch game', error);
      if (!this.destroyed) {
        this.failure.set(error);
        this.loading.set(false);
      }
    }
  }

  /** The launch's query: a preview, of the chosen release when there is one. */
  private launchQuery(): string {
    if (!this.preview) return this.continuation ? '?' + new URLSearchParams(this.continuation) : '';
    return this.release
      ? `?preview=true&release=${encodeURIComponent(this.release)}`
      : '?preview=true';
  }
}
