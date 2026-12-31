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
import { ContentNoticeComponent, FlashingConsent } from '../works/content-notice';
import { WorkPaused } from '../works/work-paused';
import { MediaSrcDirective, type MediaImage, thumbnail } from '../works/work-media';
import {
  cardId,
  cardsUrl,
  type ExploreCard,
  type ExplorePageResult,
  noticeOf,
} from './explore-card';
import { beatOf, cardLink, cardParams, challenge } from './challenge';
import { DailyStreak, type DailyChallenge } from './daily-streak';
import { ExploreWarmup, FIRST_PAGE } from './explore-warmup';
import { FeedCaption } from './feed-caption';
import { FeedChoice } from './feed-choice';
import { formatCount } from '../works/work-view';
import {
  PreviewFrameComponent,
  type PreviewRound,
  type PreviewState,
  type PreviewWin,
} from './preview-frame';
import { canStartAhead, type Device, mayLoadAhead, PreviewLaunchService } from './preview-launch';
import { FeedSlide } from './feed-slide';
import { RoundResult } from './round-result';
import { SwipeDirective } from './swipe.directive';
import { formatNumber } from '@jagveerllc/platform/i18n';
import { missingFor } from '@/core/work/needs';
import { wordFor } from '@/core/work/words';
import { WorkLibraries } from '@/core/work-libraries';
import { SingleKeys } from '@jagveerllc/platform/palette';
import { Preferences } from '@jagveerllc/platform/preferences';
import { likesOf } from '../works/work-view';
import { formatDuration } from '@/shared/utils/duration';

// Retain the trail across random deck boundaries without retaining any work documents.
const WINDOW = 256;
/** How long a card is on screen before it counts as seen. */
const SEEN_AFTER = 1000;

@Component({
  selector: 'app-explore',
  imports: [
    RouterLink,
    ContentNoticeComponent,
    FeedCaption,
    PreviewFrameComponent,
    Icon,
    RoundResult,
    ReportButton,
    ReportDialogComponent,
    DiscussionComponent,
    Dialog,
    MediaSrcDirective,
    SwipeDirective,
    WorkPaused,
  ],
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
  protected readonly starters = this.instance.canRemix;
  protected readonly choice = inject(FeedChoice);
  private readonly consent = inject(FlashingConsent);
  protected readonly noticeOf = noticeOf;
  /** The card's title has mature themes or flashes, and waits for the person to say that they want to see it. */
  protected readonly asks = computed(() => this.asksFor(this.current()));
  /** What the card's preview needs and doesn't get here: it can't start. */
  protected readonly missing = computed(() => this.missingOf(this.current()));
  /** An excerpt is there to be looked at, so the feed doesn't go on by itself after it. */
  protected readonly stays = computed(() => this.current()?.mode === 'excerpt');
  protected readonly plays = computed(
    () => !!this.current() && !this.asks() && !this.missing().length
  );
  protected readonly needs = (names: readonly string[]) => names.map(wordFor).join(', ');
  protected readonly reportLabel = $localize`Report this artifact`;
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
  private readonly loadsAhead = signal(mayLoadAhead(this.device));
  private readonly updateLimit = () => this.loadsAhead.set(mayLoadAhead(this.device));
  private readonly hidden = signal(this.document.hidden);
  private readonly pendingEnd = signal<PreviewRound | null>(null);
  /** How the round went on a card that stays: a lost one, one that someone was challenged to, or the day's. */
  protected readonly result = signal<PreviewRound | null>(null);
  /** The card that was just won, for as long as its hint is shown on the next one. */
  protected readonly justWon = signal<ExploreCard | null>(null);
  private readonly sharing = inject(LinkSharing);
  private readonly singleKeys = inject(SingleKeys);
  private readonly streak = inject(DailyStreak);
  protected readonly swiped = signal(false);
  /** With a mouse one goes on by the arrows, which are there to see. */
  private readonly touch = !!this.document.defaultView?.matchMedia?.('(pointer: coarse)').matches;
  private hintTimer?: ReturnType<typeof setTimeout>;
  private readonly frame = viewChild(PreviewFrameComponent);
  protected readonly status = signal<PreviewState>('loading');
  protected readonly paused = signal(false);
  private readonly soundOn = this.preferences.value(EXPLORE_SOUND);
  protected readonly muted = computed(() => !this.soundOn());
  protected readonly soundLabel = computed(() =>
    this.muted() ? $localize`Turn sound on` : $localize`Mute`
  );
  protected readonly audio = signal(false);
  /** It has ended, and nothing holds it: the button plays it again. */
  protected readonly over = computed(() => this.status() === 'completed' && !this.paused());
  protected readonly playbackLabel = computed(() => {
    if (this.paused()) return $localize`Resume`;
    return this.over() ? $localize`Replay` : $localize`Pause`;
  });
  protected readonly discussing = signal(false);
  protected readonly loading = signal(false);
  protected readonly failed = signal(false);
  private readonly reducedMotion = reducedMotion();
  private readonly slide = new FeedSlide(this.document, this.reducedMotion);
  private readonly deck = viewChild<ElementRef<HTMLElement>>('deck');
  private readonly surface = viewChild<ElementRef<HTMLElement>>('surface');
  private readonly launches = inject(PreviewLaunchService);
  private readonly libraries = inject(WorkLibraries);
  private readonly detector = inject(ChangeDetectorRef);
  protected readonly liking = signal<string | null>(null);
  protected readonly hint = computed(() => {
    const card = this.current();
    if (!this.plays()) return '';
    if (card?.beat) return $localize`Beat ${formatDuration(card.beat, 'second')}:time:`;
    if (card?.daily) return $localize`Today’s challenge`;
    if (this.touch && !this.swiped() && this.canAdvance()) return $localize`Swipe ↑ for next`;
    return '';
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
  /** The card after this one, when it may be loaded before anybody gets there. */
  private readonly next = computed<ExploreCard | undefined>(() => {
    const card = this.cards()[this.index() + 1];
    return this.loadsAhead() && !this.hidden() && card?.warmupAllowed !== false ? card : undefined;
  });
  protected readonly nextImage = computed(() => {
    // A work's images are metered and served with no-store. A preload would count twice.
    const cover = this.next()?.cover;
    return this.instance.publicAccess && cover?.public ? this.artwork(cover).url : null;
  });
  protected artwork(image: MediaImage) {
    return this.loadsAhead() && image.renditions.preview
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
    effect((cleanup) => {
      const card = this.current();
      if (!card || !this.choice.hidesSeen() || this.hidden() || this.asks()) return;
      const timer = setTimeout(() => this.remember(card), SEEN_AFTER);
      cleanup(() => clearTimeout(timer));
    });
    effect((cleanup) => {
      const owner = this.auth.userId();
      const next = this.next();
      if (!next || this.asksFor(next) || this.missingOf(next).length) {
        this.launches.prepare(null, owner);
        return;
      }
      // A phone can’t load two works at once.
      if (this.status() === 'loading') return;
      const surface = this.surface()?.nativeElement;
      const start = canStartAhead(this.device);
      const timer = setTimeout(() => this.launches.prepare(next, owner, surface, start), 300);
      cleanup(() => clearTimeout(timer));
    });
    effect(() => {
      if (this.status() === 'loading') this.libraries.wait();
      else this.libraries.soon();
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

  private asksFor(card: ExploreCard | undefined): boolean {
    return (
      !!card && (card.requiresAcknowledgement === true || this.consent.asks(this.noticeOf(card)))
    );
  }

  private missingOf(card: ExploreCard | undefined): readonly string[] {
    return missingFor(card?.requires, { signedIn: true }).missing;
  }

  protected toggleSound(): void {
    void this.preferences.set(EXPLORE_SOUND, this.muted());
  }

  protected finished(round: PreviewRound): void {
    const card = this.current();
    if (!card || this.slide.pending || this.status() !== 'completed') return;
    if (round.outcome === 'won') {
      this.updateCard(cardId(card), { best: Math.min(card.best ?? Infinity, round.seconds) });
      if (card.daily) this.streak.win(card.daily);
    }
    if (this.stays()) return;
    // Who lost can try once more. A win goes on by itself, unless somebody waits for its time.
    if (round.outcome === 'lost' || card.beat || card.daily) this.result.set(round);
    else this.pendingEnd.set(round);
  }

  ngOnDestroy(): void {
    this.slide.cancel();
    this.launches.prepare(null, null);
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
    this.swiped.set(false);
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
    const waits = this.asksFor(card) || this.missingOf(card).length > 0;
    this.status.set(waits ? 'ready' : 'loading');
  }

  /** Someone who asked for less motion starts it themselves, when its maker says that it can make people dizzy. */
  private still({ accessibility }: ExploreCard): boolean {
    return this.reducedMotion() && accessibility?.hazards.includes('motionSimulation') === true;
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
    const [workId, id] = [query.get('work'), query.get('preview')];
    if (!workId || !id) return null;
    const beat = beatOf(query.get('beat'));
    return {
      card: this.http.get<ExploreCard[]>(cardsUrl({ workId }), inlineErrors()).pipe(
        timeout(12000),
        map((rows) => {
          const card = rows.find((row) => row.preview === id);
          return card && beat ? { ...card, beat } : card;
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

  private waitingOutcome?: PreviewRound;

  protected move(step: 1 | -1, round?: PreviewRound): void {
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

  private showCard(next: number, round?: PreviewRound): void {
    const before = this.current();
    this.pendingEnd.set(null);
    this.result.set(null);
    this.deferredAdvance = false;
    this.swiped.set(true);
    clearTimeout(this.hintTimer);
    this.justWon.set(round ? (before ?? null) : null);
    if (round) this.hintTimer = setTimeout(() => this.justWon.set(null), 8000);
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

  /** The person wants to see this title. After a yes to mature themes its cards come again, with all that is on them. */
  protected acknowledged(card: ExploreCard): void {
    if (!card.requiresAcknowledgement) {
      this.prepare(card);
      this.pin(card);
      return;
    }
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
    if (this.over()) this.replay();
    else {
      this.paused.update((value) => !value);
      if (!this.paused()) this.frame()?.focus();
    }
  }

  protected replay(): void {
    this.deferredAdvance = false;
    this.pendingEnd.set(null);
    this.result.set(null);
    this.paused.set(false);
    this.frame()?.restart();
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
    const target = event.target instanceof Element ? event.target : null;
    if (target?.closest('input,textarea,select,[role=dialog],[contenteditable]')) return;
    if (!this.current()) return;
    // Out of a game Shift+Tab can lead to the header: the way on works from there too.
    if (event.key === 'PageDown' || event.key === 'PageUp')
      this.move(event.key === 'PageDown' ? 1 : -1);
    else if (target?.closest('header')) return;
    else if (this.singleKeys.pressed(event) === 'p') this.togglePause();
    else return;
    event.preventDefault();
  }

  protected likeLabel({ liked, workTitle, counts }: ExploreCard): string {
    const likes = likesOf(counts.likes);
    return liked
      ? $localize`Unlike ${workTitle}:title:, ${likes}:likes:`
      : $localize`Like ${workTitle}:title:, ${likes}:likes:`;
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
    this.liking.set(card.workId);
    const url = '/api/works/' + encodeURIComponent(card.workId) + '/like';
    type Result = { liked: boolean; likes: number };
    const request = card.liked
      ? this.http.delete<Result>(url, inlineErrors())
      : this.http.put<Result>(url, null, inlineErrors());
    this.pending.add(
      request.pipe(timeout(12000)).subscribe({
        next: (saved) => {
          this.liking.set(null);
          this.updateWork(card.workId, { liked: saved.liked, likes: saved.likes });
        },
        error: () => {
          this.liking.set(null);
          this.toast.warning($localize`Your like couldn’t be saved. Try again.`);
        },
      })
    );
  }

  protected updateWork(
    id: string,
    patch: { liked?: boolean; likes?: number; comments?: number }
  ): void {
    const { liked, ...counts } = patch;
    this.cards.update((cards) =>
      cards.map((c) =>
        c.workId === id ? { ...c, counts: { ...c.counts, ...counts }, liked: liked ?? c.liked } : c
      )
    );
  }

  private updateCard(id: string, patch: Pick<Partial<ExploreCard>, 'best' | 'completed'>): void {
    this.cards.update((cards) =>
      cards.map((card) => (cardId(card) === id ? { ...card, ...patch } : card))
    );
  }

  protected won(win: PreviewWin): void {
    this.updateCard(win.previewId, { completed: true });
  }
}
