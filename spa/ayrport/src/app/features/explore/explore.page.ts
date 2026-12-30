import { DOCUMENT } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectorRef,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  OnDestroy,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, ROUTER_OUTLET_DATA, Router, RouterLink } from '@angular/router';
import { Observable, Subscription, map, timeout } from 'rxjs';
import { Icon } from '@/shared/components/icon';
import { AuthService } from '@jagveerllc/platform/auth';
import { Instance } from '@/core/instance';
import { EXPLORE_SOUND } from '@/core/preferences';
import { Dialog, LinkSharing, ToastService, reducedMotion } from '@jagveerllc/platform/ui';
import { inlineErrors } from '@jagveerllc/platform/http';
import { ReportButton, ReportDialogComponent } from '@jagveerllc/platform/accounts';
import { DiscussionComponent } from '../discussion/discussion';
import { ContentNoticeComponent } from '../games/content-notice';
import { MediaSrcDirective, type MediaImage, thumbnail } from '../games/game-media';
import { Player } from '../works/player';
import { cardId, cardsUrl, type ExploreCard, type ExplorePageResult, isGame } from './explore-card';
import type { GameletState } from './card-frame';
import { beatOf, cardLink, cardParams, challenge } from './challenge';
import { DailyStreak, type DailyChallenge } from './daily-streak';
import { ExploreWarmup, feedWarmCount, FIRST_PAGE } from './explore-warmup';
import { ExcerptFrame } from './excerpt-frame';
import { FeedCaption } from './feed-caption';
import { FeedChoice } from './feed-choice';
import { FeedWorks } from './feed-works';
import { formatCount } from '../games/game-card';
import { GameletFrameComponent, GameletWin, GameletRound, GameletSound } from './gamelet-frame';
import { canStartAhead, type Device, GameletLaunchService } from './gamelet-launch';
import { FeedSlide } from './feed-slide';
import { RoundResult } from './round-result';
import { SwipeDirective } from './swipe.directive';
import { WorkFrame } from './work-frame';
import { formatNumber } from '@jagveerllc/platform/i18n';
import { SingleKeys } from '@jagveerllc/platform/palette';
import { Preferences } from '@jagveerllc/platform/preferences';
import { likesOf } from '../games/game-card';
import { formatDuration } from '@/shared/utils/duration';

// Retain the trail across random deck boundaries without retaining any game documents.
const WINDOW = 256;
/** How long a card is on screen before it counts as seen. */
const SEEN_AFTER = 1000;

@Component({
  selector: 'app-explore',
  imports: [
    RouterLink,
    ContentNoticeComponent,
    FeedCaption,
    GameletFrameComponent,
    Icon,
    ExcerptFrame,
    WorkFrame,
    RoundResult,
    ReportButton,
    ReportDialogComponent,
    DiscussionComponent,
    Dialog,
    MediaSrcDirective,
    SwipeDirective,
  ],
  providers: [FeedWorks],
  host: {
    class: 'relative block overflow-clip',
    '(document:keydown)': 'key($event)',
    '(document:visibilitychange)': 'visibilityChanged()',
  },
  templateUrl: './explore.page.html',
  styleUrl: './explore.page.css',
})
export class ExplorePage implements OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly http = inject(HttpClient);
  private readonly warmup = inject(ExploreWarmup);
  private readonly instance = inject(Instance);
  protected readonly starters = this.instance.showsStarters;
  protected readonly choice = inject(FeedChoice);
  protected readonly works = inject(FeedWorks);
  private readonly player = inject(Player);
  /** The card's title has mature themes, and it waits for the person to say that they want to see it. */
  protected readonly asks = computed(() => this.current()?.requiresAcknowledgement === true);
  protected readonly isStory = computed(() => this.current()?.kind === 'story');
  /** What is over when it ends, and then waits for the person. After a game the feed goes on by itself. */
  protected readonly stays = computed(() => this.isStory() || this.current()?.kind === 'track');
  /** There is something to pause: a poem and a still picture have nothing. */
  protected readonly plays = computed(() => {
    const card = this.current();
    if (this.asks()) return false;
    if (card?.kind === 'image')
      return (
        this.works.of(card)?.images.some((image) => image.animated) ??
        !!card.cover?.renditions.full.animated
      );
    return !!card && card.kind !== 'poem';
  });
  protected readonly reportLabel = computed(() => {
    const kind = this.current()?.kind;
    return kind === 'story'
      ? $localize`Report this story`
      : kind === 'game'
        ? $localize`Report this game`
        : $localize`Report this work`;
  });
  protected readonly like = $localize`Like`;
  protected readonly unlike = $localize`Unlike`;
  private readonly document = inject(DOCUMENT);
  private readonly preferences = inject(Preferences);
  private readonly toast = inject(ToastService);
  private readonly shell = inject(ROUTER_OUTLET_DATA, { optional: true });
  protected readonly menuOpen = computed(
    () => (this.shell?.() as { menuOpen?: boolean } | undefined)?.menuOpen === true
  );
  private readonly auth = inject(AuthService);
  private readonly device: Device = this.document.defaultView?.navigator ?? {};
  private readonly warmLimit = signal(feedWarmCount(this.device));
  private readonly updateLimit = () => this.warmLimit.set(feedWarmCount(this.device));
  private readonly hidden = signal(this.document.hidden);
  private readonly pendingEnd = signal<GameletRound | null>(null);
  /** How the round went on a card that stays: one that someone was challenged to, or the day's. */
  protected readonly result = signal<GameletRound | null>(null);
  protected readonly feedback = signal('');
  /** The card that was just won, for as long as its hint is shown on the next one. */
  protected readonly justWon = signal<ExploreCard | null>(null);
  private readonly sharing = inject(LinkSharing);
  private readonly singleKeys = inject(SingleKeys);
  private readonly streak = inject(DailyStreak);
  protected readonly swiped = signal(false);
  private hintTimer?: ReturnType<typeof setTimeout>;
  private readonly frame = viewChild(GameletFrameComponent);
  private readonly excerpt = viewChild(ExcerptFrame);
  private readonly work = viewChild(WorkFrame);
  private readonly stage = computed(() => this.frame() ?? this.excerpt() ?? this.work());
  protected readonly status = signal<GameletState>('loading');
  protected readonly paused = signal(false);
  private readonly soundOn = this.preferences.value(EXPLORE_SOUND);
  protected readonly muted = computed(() => !this.soundOn());
  protected readonly sound = signal<GameletSound | null>(null);
  protected readonly blocked = computed(() => !this.muted() && this.sound() === 'blocked');
  protected readonly soundLabel = computed(() =>
    this.muted()
      ? $localize`Turn sound on`
      : this.blocked()
        ? this.current()?.kind === 'track'
          ? $localize`Mute. Tap Play to allow sound.`
          : $localize`Mute. Tap the game to allow sound.`
        : $localize`Mute`
  );
  protected readonly audio = signal(false);
  protected readonly playbackLabel = computed(() =>
    this.status() === 'completed'
      ? $localize`Replay`
      : this.current()?.mode
        ? this.paused()
          ? $localize`Restart preview`
          : $localize`Stop preview`
        : this.paused()
          ? $localize`Resume`
          : $localize`Pause`
  );
  protected readonly discussing = signal(false);
  protected readonly loading = signal(false);
  protected readonly failed = signal(false);
  private readonly reducedMotion = reducedMotion();
  private readonly slide = new FeedSlide(this.document, this.reducedMotion);
  private readonly deck = viewChild<ElementRef<HTMLElement>>('deck');
  private readonly surface = viewChild<ElementRef<HTMLElement>>('surface');
  private readonly launches = inject(GameletLaunchService);
  private readonly detector = inject(ChangeDetectorRef);
  protected readonly liking = signal<string | null>(null);
  protected readonly hint = computed(() => {
    const card = this.current();
    if (this.feedback()) return this.feedback();
    if (this.asks()) return '';
    if (card?.beat) return $localize`Beat ${formatDuration(card.beat, 'second')}:time:`;
    if (card?.daily) return $localize`Today’s challenge`;
    if (this.blocked() && card?.kind === 'game') return $localize`Tap game for sound`;
    if (this.isStory() && this.status() === 'completed') return $localize`End of excerpt`;
    if (!this.swiped() && this.canAdvance()) return $localize`Swipe ↑ for next`;
    return this.isStory() ? $localize`Excerpt` : '';
  });
  protected readonly index = signal(0);
  protected readonly cards = signal<ExploreCard[]>([]);
  protected readonly current = computed<ExploreCard | undefined>(() => this.cards()[this.index()]);
  protected readonly canAdvance = computed(
    () =>
      this.index() + 1 < this.cards().length ||
      !!this.cursor() ||
      this.failed() ||
      this.loading() ||
      this.cards().length > 1 ||
      // Past the last one it says that everything was seen.
      this.choice.hidesSeen()
  );
  /** The next games, however many other cards are before them: they take longest to start. */
  protected readonly upcoming = computed(() =>
    this.hidden()
      ? []
      : this.cards()
          .slice(this.index() + 1)
          .filter(isGame)
          .filter((card) => card.warmupAllowed !== false)
          .slice(0, this.warmLimit())
  );
  /** The card after this one, when it may be loaded ahead of time. */
  private readonly next = computed<ExploreCard | undefined>(() => {
    const card = this.cards()[this.index() + 1];
    return this.warmLimit() && !this.hidden() && card?.warmupAllowed !== false ? card : undefined;
  });
  protected readonly nextImage = computed(() => {
    const next = this.next();
    // A work's images are metered and served with no-store. A preload would count twice.
    if (next?.kind !== 'game' && next?.kind !== 'story') return null;
    const cover = next.cover;
    return this.instance.publicAccess && cover?.public ? this.artwork(cover).url : null;
  });
  protected readonly sharp = computed(() => this.warmLimit() > 0);
  protected artwork(image: MediaImage) {
    return this.warmLimit() && image.renditions.preview
      ? image.renditions.preview
      : thumbnail(image);
  }
  protected readonly count = formatCount;
  private pending = new Subscription();
  private readonly cursor = signal<string | null>(null);
  private readonly cursors = new Set<string>();
  private deferredAdvance = false;
  private readonly seen = new Set<string>();
  /** The cards that the server knows as seen. */
  private readonly marked = new Set<string>();
  protected readonly startingOver = signal(false);

  constructor() {
    effect(() => {
      this.auth.userId();
      this.choice.query();
      untracked(() => this.open());
    });
    effect(() => {
      const next = this.next();
      // The one before too, for the way back.
      const near = this.cards().slice(Math.max(0, this.index() - 1), this.index() + 1);
      untracked(() => this.works.keep(next ? [...near, next] : near));
    });
    effect((cleanup) => {
      const card = this.current();
      if (!card || !this.choice.hidesSeen() || this.hidden() || this.asks()) return;
      const timer = setTimeout(() => this.remember(card), SEEN_AFTER);
      cleanup(() => clearTimeout(timer));
    });
    effect((cleanup) => {
      const owner = this.auth.userId();
      const games = this.upcoming();
      if (this.hidden()) this.launches.prepare([], owner);
      // A phone can’t load two games at once.
      if (!games.length || this.status() === 'loading') return;
      const start = canStartAhead(this.device, this.current()?.kind === 'game');
      const surface = this.surface()?.nativeElement;
      const timer = setTimeout(() => this.launches.prepare(games, owner, surface, start), 300);
      cleanup(() => clearTimeout(timer));
    });
    this.device.connection?.addEventListener?.('change', this.updateLimit);
    this.document.defaultView?.addEventListener('offline', this.updateLimit);
    this.document.defaultView?.addEventListener('online', this.updateLimit);
    effect(() => {
      const outcome = this.pendingEnd();
      if (outcome && !this.hidden() && !this.menuOpen() && !this.discussing() && !this.paused()) {
        untracked(() => {
          this.pendingEnd.set(null);
          this.move(1, outcome);
        });
      }
    });
  }

  protected visibilityChanged(): void {
    this.hidden.set(this.document.hidden);
  }

  protected toggleSound(): void {
    this.sound.set(null);
    void this.preferences.set(EXPLORE_SOUND, this.muted());
  }

  protected audioState(sound: GameletSound): void {
    this.sound.set(sound);
    this.audio.set(sound !== 'silent');
  }

  protected finished(round: GameletRound): void {
    const card = this.current();
    if (card?.kind !== 'game' || this.slide.pending || this.status() !== 'completed') return;
    if (round.outcome === 'won') {
      this.updateCard(cardId(card), { best: Math.min(card.best ?? Infinity, round.seconds) });
      if (card.daily) this.streak.win(card.daily);
    }
    if (card.beat || card.daily) this.result.set(round);
    else this.pendingEnd.set(round);
  }

  protected stepFromFrame(step: 1 | -1): void {
    // Ignore duplicate events from a frame that's already being replaced.
    const before = this.current();
    // A game that asks for the next one after its own ending doesn't take the result away.
    const shown = this.status() === 'completed' && this.result();
    if (this.status() !== 'loading' && !this.pendingEnd() && !this.deferredAdvance && !shown)
      this.move(step);
    if (!this.slide.pending && before === this.current()) this.frame()?.stay();
  }

  ngOnDestroy(): void {
    this.slide.cancel();
    this.launches.prepare([], null);
    this.device.connection?.removeEventListener?.('change', this.updateLimit);
    this.document.defaultView?.removeEventListener('offline', this.updateLimit);
    this.document.defaultView?.removeEventListener('online', this.updateLimit);
    clearTimeout(this.hintTimer);
    this.pending.unsubscribe();
  }

  // Only stable IDs are shareable. A Back from the reader can recheck access, including for the first card.
  private pin(card?: ExploreCard): void {
    // One that still asks would open with nothing but the question.
    const queryParams = card && !card.requiresAcknowledgement ? cardParams(card) : {};
    void this.router.navigate([], { relativeTo: this.route, replaceUrl: true, queryParams });
  }

  protected open(): void {
    this.slide.cancel();
    this.pending.unsubscribe();
    this.pending = new Subscription();
    this.loading.set(false);
    this.paused.set(false);
    this.discussing.set(false);
    this.sound.set(null);
    this.swiped.set(false);
    this.feedback.set('');
    this.pendingEnd.set(null);
    this.result.set(null);
    this.justWon.set(null);
    this.liking.set(null);
    this.audio.set(false);
    this.index.set(0);
    this.cards.set([]);
    this.status.set('loading');
    this.waitingOutcome = undefined;
    this.cursor.set(null);
    this.cursors.clear();
    this.deferredAdvance = false;
    this.seen.clear();
    this.marked.clear();
    const link = this.linked();
    if (!link) {
      this.loadPage(true);
      return;
    }
    this.warmup.discard();
    this.loading.set(true);
    this.failed.set(false);
    const done = (card?: ExploreCard) => {
      if (card) {
        this.show([card]);
      } else {
        this.pin();
        this.toast.info(link.missing);
      }
      this.loading.set(false);
      this.loadPage();
    };
    this.pending.add(link.card.subscribe({ next: done, error: () => done() }));
  }

  /** The first cards. */
  private show(cards: ExploreCard[]): void {
    for (const card of cards) this.seen.add(cardId(card));
    this.prepare(cards[0]);
    this.cards.set(cards);
  }

  private prepare(card: ExploreCard): void {
    this.paused.set(this.still(card));
    this.status.set(card.requiresAcknowledgement ? 'ready' : 'loading');
  }

  /** Someone who asked for less motion starts an animation themselves. */
  private still(card: ExploreCard): boolean {
    return card.kind === 'image' && this.reducedMotion();
  }

  /** The card that the page's address asks for, and what to say when it isn't there. */
  private linked(): { card: Observable<ExploreCard | undefined>; missing: string } | null {
    const query = this.route.snapshot.queryParamMap;
    if (query.has('daily'))
      return {
        card: this.http.get<DailyChallenge<ExploreCard>>('/api/explore/daily', inlineErrors()).pipe(
          timeout(12000),
          map(({ day, challenge }) => (challenge ? { ...challenge, daily: day } : undefined))
        ),
        missing: $localize`There’s no challenge today. Showing more from Explore.`,
      };
    // Where the cards of the title are, and which of them it is.
    const find = (kind: ExploreCard['kind'], gameId: string | null, id: string | null) =>
      gameId && id ? { url: cardsUrl({ kind, gameId }), id } : null;
    const link =
      find('poem', query.get('work'), query.get('work')) ??
      find('story', query.get('story'), query.get('excerpt')) ??
      find('game', query.get('game'), query.get('gamelet'));
    if (!link) return null;
    const beat = beatOf(query.get('beat'));
    return {
      card: this.http.get<ExploreCard[]>(link.url, inlineErrors()).pipe(
        timeout(12000),
        map((rows) => {
          const card = rows.find((row) => cardId(row) === link.id);
          return card?.kind === 'game' && beat ? { ...card, beat } : card;
        })
      ),
      missing: $localize`That’s no longer in Explore. Here is something else.`,
    };
  }

  private loadPage(fromHome = false): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.failed.set(false);
    const cursor = this.cursor();
    const url =
      FIRST_PAGE + this.choice.query() + (cursor ? '&cursor=' + encodeURIComponent(cursor) : '');
    const page =
      (fromHome ? this.warmup.take() : null) ??
      this.http.get<ExplorePageResult>(url, inlineErrors()).pipe(timeout(12000));
    this.pending.add(
      page.subscribe({
        next: (page) => {
          this.loading.set(false);
          const cards = this.cards();
          if (!cursor && cards.length) {
            // A fresh random page may repeat a card from the previous deck.
            // Keep the history and avoid repeating the current card on the boundary.
            this.cursors.clear();
            this.seen.clear();
            this.seen.add(cardId(cards[cards.length - 1]));
          }
          const incoming = page.items.filter((row) => {
            if (this.seen.has(cardId(row))) return false;
            this.seen.add(cardId(row));
            return true;
          });
          // A bounded server page may be empty when every candidate is temporarily offline.
          if (cursor) this.cursors.add(cursor);
          const nextCursor =
            page.nextCursor && !this.cursors.has(page.nextCursor) ? page.nextCursor : null;
          this.cursor.set(nextCursor);
          if (!incoming.length && nextCursor) {
            this.loadPage();
            return;
          }
          if (cards.length) this.cards.set([...cards, ...incoming]);
          else if (incoming.length) {
            this.show(incoming);
            this.pin(incoming[0]);
          }
          if (this.deferredAdvance) {
            this.deferredAdvance = false;
            if (incoming.length) {
              if (this.waitingOutcome) this.pendingEnd.set(this.waitingOutcome);
              else this.move(1);
            } else if (!nextCursor && this.choice.hidesSeen()) {
              // Every card there is was seen.
              this.cards.set([]);
              this.index.set(0);
              this.pin();
            }
            this.waitingOutcome = undefined;
          }
        },
        error: () => {
          this.loading.set(false);
          this.failed.set(true);
          if (this.deferredAdvance)
            this.toast.warning($localize`Couldn’t load more. Press Next to retry.`);
          this.deferredAdvance = false;
        },
      })
    );
  }

  private waitingOutcome?: GameletRound;

  protected move(step: 1 | -1, round?: GameletRound): void {
    const deck = this.deck()?.nativeElement;
    if (!deck || this.slide.pending || this.discussing() || this.menuOpen() || !this.current())
      return;
    if (step === 1 && !this.canAdvance() && !this.loading()) return;
    const next = this.index() + step;
    if (next < 0) return;
    // Who passes a title by without opening it isn't asked about it again.
    if (step === 1 && this.asks() && this.choice.hidesSeen()) this.remember(this.current()!);
    if (next >= this.cards().length) {
      this.deferredAdvance = true;
      this.waitingOutcome = round;
      this.loadPage();
      return;
    }
    this.slide.change(deck, step, () => {
      this.showCard(next, round);
      this.detector.detectChanges();
    });
  }

  /** Tells the server that this card was seen. */
  private remember(card: ExploreCard): void {
    const id = cardId(card);
    if (this.marked.has(id)) return;
    this.marked.add(id);
    // A card that couldn't be kept comes up once more, which is no reason to interrupt.
    this.choice.markSeen(id).subscribe({ error: () => this.marked.delete(id) });
  }

  private showCard(next: number, round?: GameletRound): void {
    const before = this.current();
    const told = this.frame()?.showedResult;
    this.pendingEnd.set(null);
    this.result.set(null);
    this.deferredAdvance = false;
    this.swiped.set(true);
    this.sound.set(null);
    clearTimeout(this.hintTimer);
    const won = round?.outcome === 'won';
    this.justWon.set(won && before ? before : null);
    this.feedback.set(
      told || won
        ? ''
        : round?.outcome === 'timeout'
          ? $localize`Time’s up`
          : round
            ? $localize`Round lost`
            : ''
    );
    if (round)
      this.hintTimer = setTimeout(
        () => {
          this.feedback.set('');
          this.justWon.set(null);
        },
        won ? 8000 : 2200
      );
    this.audio.set(false);
    if (next >= WINDOW) {
      this.cards.update((list) => list.slice(next - WINDOW + 1));
      next = WINDOW - 1;
    }
    this.index.set(next);
    const current = this.current()!;
    this.prepare(current);
    this.pin(current);
    const left = this.cards().length - 1 - next;
    if (left === 0 || (this.cursor() && left < 3)) this.loadPage();
  }

  /** The person wants to see this title: its cards come again, now with all that is on them. */
  protected acknowledged(card: ExploreCard): void {
    this.pending.add(
      this.http
        .get<ExploreCard[]>(cardsUrl(card), inlineErrors())
        .pipe(timeout(12000))
        .subscribe({
          next: (rows) => {
            const full = new Map(rows.map((row) => [cardId(row), row]));
            this.cards.update((cards) =>
              cards.map((old) => {
                const row = old.requiresAcknowledgement && full.get(cardId(old));
                return row ? ({ ...row, beat: old.beat } as ExploreCard) : old;
              })
            );
            const current = this.current();
            if (!current || cardId(current) !== cardId(card)) return;
            this.prepare(current);
            this.pin(current);
          },
          error: () => this.toast.warning($localize`Couldn’t load it. Try again.`),
        })
    );
  }

  protected startOver(): void {
    this.startingOver.set(true);
    this.choice.startOver().subscribe({
      next: () => {
        this.startingOver.set(false);
        this.open();
      },
      error: () => {
        this.startingOver.set(false);
        this.toast.warning($localize`Couldn’t start over. Try again.`);
      },
    });
  }

  /** Comments, or the report where there are none. Signing in from either comes back to this card. */
  protected discuss(card: ExploreCard): void {
    this.pin(card);
    this.discussing.set(true);
  }

  protected togglePause(): void {
    if (
      this.discussing() ||
      this.menuOpen() ||
      !this.plays() ||
      this.status() === 'loading' ||
      this.status() === 'error'
    )
      return;
    if (this.status() === 'completed') this.replay();
    else {
      this.paused.update((value) => !value);
      if (!this.paused()) this.stage()?.focus();
    }
  }

  protected replay(): void {
    this.deferredAdvance = false;
    this.pendingEnd.set(null);
    this.result.set(null);
    this.paused.set(false);
    this.stage()?.restart();
  }

  protected key(event: KeyboardEvent): void {
    if (
      this.menuOpen() ||
      event.defaultPrevented ||
      event.altKey ||
      event.ctrlKey ||
      event.metaKey ||
      event.repeat
    )
      return;
    if (this.discussing()) return;
    if (
      event.target instanceof Element &&
      event.target.closest('header,input,textarea,select,[role=dialog],[contenteditable]')
    )
      return;
    if (!this.current()) return;
    if (event.key === 'PageDown' || event.key === 'PageUp')
      this.move(event.key === 'PageDown' ? 1 : -1);
    else if (this.singleKeys.pressed(event) === 'p') this.togglePause();
    else return;
    event.preventDefault();
  }

  protected likeLabel({ liked, gameTitle, counts }: ExploreCard): string {
    const likes = likesOf(counts.likes);
    return liked
      ? $localize`Unlike ${gameTitle}:title:, ${likes}:likes:`
      : $localize`Like ${gameTitle}:title:, ${likes}:likes:`;
  }

  protected commentsLabel({ counts }: ExploreCard): string {
    return $localize`Comments, ${formatNumber(counts.comments)}:count:`;
  }

  protected shareLabel({ title }: ExploreCard): string {
    return $localize`Share ${title}:title:`;
  }

  /** The card, or with a win of the person's own the time to beat. */
  protected async share(card: ExploreCard): Promise<void> {
    if ((await this.sharing.share(challenge(card))) === 'copied')
      this.toast.success(
        card.best ? $localize`Challenge copied. Send it to a friend.` : $localize`Link copied.`
      );
  }

  protected toggleLike(card: ExploreCard): void {
    if (!this.auth.isAuthenticated()) {
      void this.auth.login(cardLink(card));
      return;
    }
    if (this.liking()) return;
    this.liking.set(card.gameId);
    const url = '/api/games/' + encodeURIComponent(card.gameId) + '/like';
    type Result = { liked: boolean; likes: number };
    const request = card.liked
      ? this.http.delete<Result>(url, inlineErrors())
      : this.http.put<Result>(url, null, inlineErrors());
    this.pending.add(
      request.pipe(timeout(12000)).subscribe({
        next: (saved) => {
          this.liking.set(null);
          this.updateGame(card.gameId, { liked: saved.liked, likes: saved.likes });
        },
        error: () => {
          this.liking.set(null);
          this.toast.warning($localize`Your like couldn’t be saved. Try again.`);
        },
      })
    );
  }

  protected updateGame(
    id: string,
    patch: { liked?: boolean; likes?: number; comments?: number }
  ): void {
    const { liked, ...counts } = patch;
    this.cards.update((cards) =>
      cards.map((c) =>
        c.gameId === id ? { ...c, counts: { ...c.counts, ...counts }, liked: liked ?? c.liked } : c
      )
    );
  }

  private updateCard(id: string, patch: Pick<Partial<ExploreCard>, 'best' | 'completed'>): void {
    this.cards.update((cards) =>
      cards.map((card) => (cardId(card) === id ? { ...card, ...patch } : card))
    );
  }

  protected won(win: GameletWin): void {
    this.updateCard(win.gameletId, { completed: true });
  }

  /** All of the track goes on playing while its page opens. */
  protected leave(card: ExploreCard): void {
    const work = card.kind === 'track' && this.works.of(card);
    if (work && !work.purchase && !card.purchase) this.player.start(work);
  }
}
