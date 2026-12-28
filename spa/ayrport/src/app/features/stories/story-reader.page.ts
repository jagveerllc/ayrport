import { HttpClient } from '@angular/common/http';
import {
  Component,
  DOCUMENT,
  ElementRef,
  Injector,
  OnDestroy,
  ViewChild,
  afterNextRender,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, ROUTER_OUTLET_DATA, Router } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { AuthService } from '@jagveerllc/platform/auth';
import { formatNumber } from '@jagveerllc/platform/i18n';
import { Preferences } from '@jagveerllc/platform/preferences';
import { PageTitle } from '@jagveerllc/platform/shell';
import { AUTOSAVE } from '@/core/autosave-store';
import { Icon } from '@/shared/components/icon';
import { BackLink } from '@/core/page-history';
import { STORY_SPEED, STORY_SPEEDS } from '@/core/preferences';
import type { GameLifecycle, LaunchResponse } from '@/core/player-bridge';
import { Dialog } from '@jagveerllc/platform/ui';
import { inlineErrors } from '@jagveerllc/platform/http';
import { BrowserActions } from '@jagveerllc/platform/measurement';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { DiscussionComponent } from '../discussion/discussion';
import { ContentNoticeComponent } from '../games/content-notice';
import { type GameCard, needsNotice } from '../games/game-card';
import { LaunchSession } from '../games/launch-session';
import { PlayerDataApi } from '../saves/player-data-api';
import { TitleUnavailableComponent } from '@/shared/components/title-unavailable';
import {
  StoryApi,
  bookmarkLabel,
  deviceBookmark,
  type StoryCard,
  isStory,
  studioLink,
} from './story';

/** Deep links may carry a reviewed sample identity. Neither an arbitrary route nor a raw checkpoint is forwarded. */
export function launchParams(params: URLSearchParams) {
  const preview = params.get('preview') === 'true';
  const excerpt = params.get('excerpt'),
    revision = params.get('revision');
  const result = new URLSearchParams();
  if (params.has('excerpt') || params.has('revision')) {
    if (
      !excerpt ||
      !revision ||
      params.getAll('excerpt').length !== 1 ||
      params.getAll('revision').length !== 1 ||
      (preview && !params.get('release'))
    )
      throw new Error('Invalid excerpt');
    result.set('excerpt', excerpt);
    result.set('revision', revision);
  }
  if (preview) {
    result.set('preview', 'true');
    const release = params.get('release');
    if (release) result.set('release', release);
  }
  return result;
}

@Component({
  selector: 'app-story-reader',
  imports: [
    BackLink,
    Icon,
    DiscussionComponent,
    Dialog,
    ConfirmDialogComponent,
    TitleUnavailableComponent,
    ContentNoticeComponent,
  ],
  providers: [LaunchSession],
  templateUrl: './story-reader.page.html',
  host: {
    '(document:visibilitychange)': 'visibility()',
    '(window:beforeunload)': 'unload($event)',
    '(document:keydown.escape)': 'escape()',
    '(animate.leave)': 'session.finished.then($event.animationComplete)',
  },
  styles: `
    .reader {
      position: fixed;
      inset: 0;
      z-index: 50;
      background: var(--color-canvas);
      display: flex;
      flex-direction: column;
      padding-top: env(safe-area-inset-top);
    }
    .toolbar {
      display: flex;
      align-items: center;
      gap: 0.625rem;
      min-height: 3rem;
      flex: none;
      padding: 0 max(0.375rem, env(safe-area-inset-right)) 0
        max(0.375rem, env(safe-area-inset-left));
    }
    .tab {
      position: absolute;
      right: env(safe-area-inset-right);
      top: 46%;
      background: #000;
      color: #fff;
      border-radius: 1rem 0 0 1rem;
    }
    .toolbar button,
    .toolbar a,
    .speed,
    .tab {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      min-width: 2.75rem;
      min-height: 2.75rem;
      gap: 0.5rem;
      padding-inline: 0.625rem;
      border-radius: 999px;
      font-weight: 600;
    }
    .toolbar button:hover,
    .toolbar a:hover,
    .speed:hover {
      background: var(--color-surface-2);
    }
    .speed {
      flex: none;
      padding-inline-start: 0.5rem;
    }
    .speed select {
      min-height: 2.75rem;
      /* As wide as the chosen speed, not as the widest one. */
      field-sizing: content;
      border-radius: 0.625rem;
      cursor: pointer;
      font-weight: 600;
      font-variant-numeric: tabular-nums;
    }
    .speed option {
      background: var(--color-canvas);
    }
    iframe {
      min-height: 0;
      flex: 1;
      width: 100%;
      background: var(--color-canvas);
      border: none;
    }
    @media (max-width: 36rem) {
      .toolbar {
        gap: 0.125rem;
      }
      .caption {
        display: none;
      }
      .speed {
        gap: 0.125rem;
      }
    }
  `,
})
export class StoryReaderPage implements OnDestroy {
  private readonly doc = inject(DOCUMENT);
  private readonly preferences = inject(Preferences);
  protected readonly choosePlace = signal<{
    chapter: string;
    decide: (choice: 'resume' | 'try' | 'back') => void;
  } | null>(null);
  protected readonly replacePlace = signal<((accept: boolean) => void) | null>(null);
  private readonly browserActions = inject(BrowserActions);
  protected readonly auth = inject(AuthService);
  private readonly title = inject(PageTitle);
  private readonly http = inject(HttpClient);
  private readonly api = inject(StoryApi);
  private readonly data = inject(PlayerDataApi);
  private readonly router = inject(Router);
  private readonly shell = inject(ROUTER_OUTLET_DATA, { optional: true });
  private readonly route = inject(ActivatedRoute);
  private readonly params = toSignal(this.route.paramMap, {
    initialValue: this.route.snapshot.paramMap,
  });
  private readonly query = toSignal(this.route.queryParamMap, {
    initialValue: this.route.snapshot.queryParamMap,
  });
  private readonly mounted = signal(false);
  protected readonly preview = computed(() => this.query().get('preview') === 'true');
  protected readonly id = computed(() => this.params().get('storyId'));
  protected readonly details = computed(() => (this.id() ? ['/stories', this.id()] : ['/stories']));
  protected readonly studio = computed(() => studioLink(this.query().get('workspace'), this.id()));
  protected readonly returnQuery = computed(() =>
    this.preview()
      ? {
          preview: true,
          release: this.query().get('release'),
          workspace: this.query().get('workspace'),
        }
      : {}
  );
  protected readonly excerpt = computed(() => this.query().get('excerpt'));
  protected readonly card = signal<StoryCard | null>(null);
  /** Why the story can't be read: the failed request, or words of the page's own. */
  protected readonly failure = signal<unknown>(null);
  protected readonly notice = signal<{ card: GameCard; confirmed: () => void } | null>(null);
  protected readonly ready = signal(false);
  protected readonly toolbar = signal(true);
  protected readonly speeds = STORY_SPEEDS.map((rate) => ({
    rate,
    label: formatNumber(rate) + '×',
  }));
  protected readonly speedSupported = signal(false);
  protected readonly speed = this.preferences.value(STORY_SPEED);
  private readonly hide = viewChild<ElementRef<HTMLElement>>('hide');
  private readonly show = viewChild<ElementRef<HTMLElement>>('show');
  private readonly injector = inject(Injector);
  protected readonly discussing = signal(false);
  protected readonly paused = signal(false);
  protected readonly session = inject(LaunchSession);
  protected readonly saves = this.session.saves;
  protected readonly awaiting = this.session.leaveDecision;
  private readonly hidden = signal(this.doc.hidden);
  private readonly leaving = signal(false);
  private readonly stopped = computed(
    () =>
      this.hidden() ||
      !!this.replacePlace() ||
      this.discussing() ||
      this.leaving() ||
      this.paused() ||
      !!(this.shell?.() as { menuOpen?: boolean } | undefined)?.menuOpen
  );
  private readonly intent = this.router.currentNavigation()?.extras.state?.['storyIntent'];
  private epoch = 0;
  private active = false;
  private accepted = false;
  @ViewChild('reader', { static: true }) private frame!: ElementRef<HTMLIFrameElement>;

  protected readonly headline = computed(() => this.card()?.title || $localize`Story`);
  protected readonly pauseLabel = computed(() =>
    this.paused() ? $localize`Resume` : $localize`Pause`
  );

  constructor() {
    afterNextRender(() => this.mounted.set(true));
    effect(() => {
      if (!this.mounted()) return;
      const owner = this.auth.userId(),
        signedIn = this.auth.isAuthenticated();
      const id = this.id() ?? '',
        params = this.query();
      if (!this.active && this.auth.loading()) return;
      if (this.active) {
        // A changed account or launch URL may never inherit the old frame, grant, or bookmark.
        this.stop();
        this.awaiting()?.(true);
        this.discussing.set(false);
        this.card.set(null);
        this.title.set($localize`Read`);
        this.failure.set($localize`This reading session has ended. Reopen the story to continue.`);
        return;
      }
      this.active = true;
      const query = new URLSearchParams();
      for (const key of params.keys)
        for (const value of params.getAll(key)) query.append(key, value);
      untracked(() => void this.launch(id, signedIn ? owner : null, query));
    });
    effect(() => {
      const stopped = this.stopped();
      if (this.ready() && this.accepted)
        this.session.bridge?.storyControl(stopped ? 'pause' : 'resume');
    });
    // Their settings can arrive, or change on another page, while the story plays.
    effect(() => {
      this.speed();
      if (this.accepted) untracked(() => this.sendSpeed());
    });
  }
  private sendSpeed() {
    if (this.speedSupported())
      this.session.bridge?.storyControl({ type: 'speed', rate: this.speed() });
  }
  protected escape() {
    if (this.discussing()) this.discussing.set(false);
    else if (!this.toolbar()) this.showControls(true);
  }
  protected changeSpeed(value: string) {
    const rate = STORY_SPEED.read(Number(value));
    if (rate) void this.preferences.set(STORY_SPEED, rate);
  }
  /** The button that was pressed goes away: the one that takes its place gets the focus. */
  protected showControls(shown: boolean) {
    this.toolbar.set(shown);
    afterNextRender(() => (shown ? this.hide() : this.show())?.nativeElement.focus(), {
      injector: this.injector,
    });
  }
  protected visibility() {
    this.hidden.set(this.doc.hidden);
  }
  protected unload(event: BeforeUnloadEvent) {
    if (this.ready() && this.saves.unconfirmed()) event.preventDefault();
  }
  protected loaded() {
    if (!this.session.bridge || this.frame.nativeElement.contentDocument?.URL === 'about:blank')
      return;
    if (!this.ready() && !this.preview() && !this.query().has('excerpt'))
      this.browserActions.count('story_opened');
    this.ready.set(true);
  }
  private stop() {
    this.abandonLaunch();
    this.session.close(this.frame?.nativeElement);
    this.ready.set(false);
  }

  /** The session closes the frame itself, once the last offset is saved. */
  ngOnDestroy() {
    this.abandonLaunch();
  }

  /** What is still being asked or loaded for a launch has nothing to go to any more. */
  private abandonLaunch() {
    this.epoch++;
    this.choosePlace()?.decide('back');
    this.replacePlace()?.(false);
  }

  /** Give a paused reader time to flush a final offset before disposing the isolated origin. */
  canLeave(): true | Observable<boolean> {
    return (
      this.preview() || this.session.canLeave(this.ready, (waiting) => this.leaving.set(waiting))
    );
  }
  private async launch(id: string, owner: string | null, query: URLSearchParams) {
    this.notice.set(null);
    const epoch = ++this.epoch;
    const current = () => this.epoch === epoch && owner === this.session.owner();
    try {
      const params = launchParams(query);
      const preview = params.has('preview');
      const card = await firstValueFrom(this.api.story(id, preview));
      if (!current()) return;
      if (!isStory(card)) throw new Error('Story unavailable');
      if (needsNotice(card)) {
        this.notice.set({ card, confirmed: () => void this.launch(id, owner, query) });
        return;
      }
      if (card.purchase) {
        void this.router.navigate(['/stories', card.id], { replaceUrl: true });
        return;
      }
      this.card.set(card);
      this.title.set($localize`Reading ${card.title}:title:`);
      await this.session.settled(card.id);
      if (!current()) return;
      if (!preview && !params.has('excerpt')) {
        await this.session.offerDeviceSave(card, current);
        if (!current()) return;
      }
      let protect: GameLifecycle['allowStoryWrite'];
      let adopted = false;
      if (!preview && params.has('excerpt')) {
        const slot = owner ? await this.data.autosave(card.id) : await deviceBookmark(card.id);
        if (!current()) return;
        if (slot) {
          const choice = await new Promise<'resume' | 'try' | 'back'>((resolve) => {
            this.choosePlace.set({
              chapter: bookmarkLabel(slot)?.chapter || '',
              decide: (value) => {
                this.choosePlace.set(null);
                resolve(value);
              },
            });
          });
          if (!current()) return;
          if (choice === 'back') {
            void this.router.navigate(['/explore'], {
              queryParams: { story: card.id, excerpt: params.get('excerpt') },
              replaceUrl: true,
            });
            return;
          }
          if (choice === 'resume') {
            params.delete('excerpt');
            params.delete('revision');
          } else {
            protect = async (name, method, revision) => {
              if (adopted) return true;
              if (
                method !== 'save' ||
                name !== AUTOSAVE ||
                revision !== slot.revision ||
                !current() ||
                this.replacePlace()
              )
                return false;
              const accepted = await new Promise<boolean>((resolve) => {
                this.replacePlace.set((value) => {
                  this.replacePlace.set(null);
                  resolve(value);
                });
              });
              adopted = accepted && current();
              return adopted;
            };
          }
        }
      }
      const launch = await firstValueFrom(
        this.http.post<LaunchResponse>(
          '/api/stories/' +
            encodeURIComponent(card.id) +
            '/launch' +
            (params.size ? '?' + params : ''),
          null,
          inlineErrors()
        )
      );
      if (!current()) return;
      if (preview) launch.canSave = false;
      this.session.open(launch, {
        frame: this.frame.nativeElement,
        gameId: card.id,
        name: card.title,
        owner,
        preview,
        story: true,
        current,
        keep: () => !!protect && !adopted,
        events: {
          allowStoryWrite: protect,
          storySpeedSupported: () => this.speedSupported.set(true),
          ready: () => {
            this.accepted = true;
            this.sendSpeed();
            if (this.intent === 'listen' || this.intent === 'restart')
              this.session.bridge?.storyControl(this.intent);
            if (this.stopped()) this.session.bridge?.storyControl('pause');
          },
        },
      });
    } catch (error) {
      if (!current()) return;
      this.stop();
      this.failure.set(error);
    }
  }
}
