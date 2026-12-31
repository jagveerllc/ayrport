import {
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { timeout } from 'rxjs';
import { ToastService } from '@jagveerllc/platform/ui';
import { inlineErrors } from '@jagveerllc/platform/http';
import { CardFrame, type FrameSession, type PreviewState } from './card-frame';
import { isChallenge } from './explore-card';
import { RoundClock } from './round-clock';
import {
  CHANNEL,
  type PreviewLaunch,
  previewPath,
  type PreviewMessage,
  PreviewLaunchService,
  type PreviewSession,
} from './preview-launch';

export type PreviewSound = 'blocked' | 'playing' | 'muted' | 'silent';
export type PreviewOutcome = 'won' | 'lost' | 'timeout';
/** How a round ended, and after how many seconds of play. */
export interface PreviewRound {
  outcome: PreviewOutcome;
  seconds: number;
}
interface PendingResult extends PreviewRound {
  remaining: number;
  since?: number;
  timer?: ReturnType<typeof setTimeout>;
}
/** How long a work that was started ahead has to answer. A phone short of memory may have closed it meanwhile. */
const ANSWER_MS = 2500;
interface ActiveLaunch extends FrameSession, PreviewSession {
  launch: PreviewLaunch;
  path: string;
}

export interface PreviewWin {
  workId: string;
  previewId: string;
  completed: boolean;
  firstWin: boolean;
  achievementId: string | null;
}

@Component({
  selector: 'app-preview-frame',
  template: `
    <div
      #mount
      class="absolute inset-0"
      [class.pointer-events-none]="suspended() || state() === 'loading'"
    ></div>
    @if (state() === 'error') {
      <div
        class="absolute inset-0 flex flex-col items-center justify-center gap-4 bg-surface p-4 text-center"
      >
        <p role="status" i18n>This gamelet couldn’t load.</p>
        <button type="button" class="btn btn-secondary" (click)="restart()" i18n>Try again</button>
      </div>
    } @else {
      @if (state() === 'loading') {
        <div
          class="pointer-events-none absolute inset-x-0 bottom-6 flex justify-center"
          role="status"
        >
          <div
            class="flex items-center gap-3 rounded-full border border-white/15 bg-black/70 px-4 py-2 text-sm font-medium text-white"
          >
            <span class="spinner" aria-hidden="true"></span>
            @if (progress(); as amount) {
              <progress
                class="h-1.5 w-28 accent-sky-300"
                [value]="amount"
                max="1"
                aria-label="Loading gamelet"
                i18n-aria-label
              ></progress>
              <span>{{ percent(amount) }}%</span>
            } @else {
              <ng-container i18n>Starting…</ng-container>
            }
          </div>
          <span class="sr-only" i18n>Loading {{ title() }}</span>
        </div>
      }
    }
  `,
})
export class PreviewFrameComponent extends CardFrame<ActiveLaunch> {
  protected readonly progress = signal(0);
  protected readonly percent = (n: number) => Math.floor(n * 100);

  readonly audioAvailable = output<boolean>();
  readonly soundChange = output<PreviewSound>();
  readonly finished = output<PreviewRound>();
  readonly step = output<1 | -1>();
  readonly pauseRequest = output<void>();
  readonly win = output<PreviewWin>();

  private readonly launches = inject(PreviewLaunchService);
  private readonly life = inject(DestroyRef);
  private readonly toast = inject(ToastService);
  protected frame?: HTMLIFrameElement;
  private handshake?: ReturnType<typeof setInterval>;
  protected readonly suspended = computed(() => this.paused() || this.hidden());
  private readonly controllable = computed(
    () => this.state() === 'ready' || this.state() === 'started'
  );
  private deadline?: ReturnType<typeof setTimeout>;
  // Only a challenge talks to the app. Any other preview is a page that can't be paused, so its browsing context
  // stops when it is covered or hidden, and a fresh one-use launch shows it again.
  private readonly independent = signal(false);
  private readonly stopped = computed(() => this.independent() && this.suspended());
  private recording = false;
  private result?: PendingResult;
  private readonly clock = new RoundClock();

  /** The work announced its own result, so the next card needn’t show it. */
  get showedResult(): boolean {
    return this.result !== undefined;
  }

  constructor() {
    super();
    effect((cleanup) => {
      const slot = this.destination();
      if (this.stopped()) {
        untracked(() => this.setState('ready'));
        return;
      }
      const mount = this.mount().nativeElement;
      untracked(() => {
        this.recording = false;
        this.progress.set(0);
        this.setState('loading');
        const subscription = this.launches.launch(slot, slot.owner, slot.preview, mount).subscribe({
          next: (session) => {
            if (this.auth.userId() !== slot.owner) return;
            try {
              this.independent.set(!isChallenge(session.launch));
              if (this.stopped()) return;
              const { frame, received } = session;
              this.frame = frame;
              frame.title = this.title();
              frame.onload = () => this.initialize();
              const child = frame.contentWindow!;
              this.session = { ...session, child, owner: slot.owner, path: previewPath(slot) };
              this.deadline = setTimeout(() => this.fail(), 90000);
              if (received) this.takeOver(this.session, received);
              else this.launches.enter(session);
            } catch {
              this.fail();
            }
          },
          error: () => this.fail(),
        });
        cleanup(() => {
          subscription.unsubscribe();
          this.clearResult();
          this.clearTimers();
          this.send('dispose');
          mount.replaceChildren();
          this.frame = undefined;
          this.session = undefined;
        });
      });
    });
    effect(() => {
      const paused = this.suspended();
      const muted = this.muted();
      this.syncResultTimer();
      this.clock.run(!paused && this.controllable());
      if (this.controllable()) this.direct(paused, muted);
    });
  }

  private direct(paused: boolean, muted: boolean): void {
    if (!this.session || this.independent()) return;
    if (this.frame) this.frame.tabIndex = paused ? -1 : 0;
    this.send('mute', { muted: muted || paused });
    this.send(paused ? 'pause' : 'resume');
  }

  protected override setState(value: PreviewState): void {
    if (value !== 'loading') this.clearTimers();
    if (value === 'ready' && this.frame) {
      this.frame.classList.remove('opacity-0');
      this.frame.tabIndex = this.suspended() ? -1 : 0;
    }
    super.setState(value);
  }

  private clearTimers(): void {
    clearTimeout(this.deadline);
    clearInterval(this.handshake);
    this.handshake = undefined;
  }

  private fail(): void {
    this.clearResult();
    const prepared = this.session?.promoted || this.session?.received;
    if (prepared && this.state() === 'loading') {
      this.relaunch();
      return;
    }
    this.session = undefined;
    this.mount().nativeElement.replaceChildren();
    this.setState('error');
  }

  private relaunch(): void {
    this.attempt.update((v) => v + 1);
  }

  /** Goes on with a work that was started ahead: what it said meanwhile counts from now. */
  private takeOver(session: ActiveLaunch, received: PreviewMessage[]): void {
    for (const message of received) this.handle(session, message);
    if (!this.controllable()) {
      this.initialize();
      return;
    }
    this.direct(this.suspended(), this.muted());
    // It has reported its sound, so it also answers the `mute` it just got.
    if (received.some((message) => message.event === 'audioState'))
      this.deadline = setTimeout(() => this.relaunch(), ANSWER_MS);
  }

  protected initialize(): void {
    // The ticket exchange and the final document can both fire load. Only the final runtime answers.
    if (!this.session || this.independent() || this.frame?.contentWindow !== this.session.child)
      return;
    if (this.state() === 'loading' && !this.handshake)
      this.handshake = setInterval(() => this.initialize(), 1000);
    this.send('initialize', {
      muted: this.muted() || this.suspended(),
      paused: this.suspended(),
      autoplay: true,
      reducedMotion: this.reducedMotion(),
    });
  }

  private send(event: string, payload: object = {}): void {
    this.post({ type: CHANNEL, event, payload });
  }

  protected receive(event: MessageEvent): void {
    const session = this.from(event);
    const message = event.data;
    if (session && message.type === CHANNEL && message.nonce === session.launch.bridgeNonce)
      this.handle(session, message);
  }

  private handle(session: ActiveLaunch, message: PreviewMessage): void {
    if (this.state() === 'error') return;
    if (message.event === 'error') {
      this.fail();
      return;
    }
    if (this.state() === 'loading') {
      if (message.event === 'package') {
        this.launches.sendPackage(session);
        return;
      }
      if (message.event === 'loading') {
        const fraction = message.payload?.fraction;
        if (typeof fraction === 'number' && fraction > this.progress() && fraction <= 1)
          this.progress.set(fraction);
        return;
      }
      if (message.event === 'ready') {
        session.bytes = null;
        this.audioAvailable.emit(message.payload?.audio !== false);
        this.setState('ready');
        this.clock.reset(!this.suspended());
        const active = this.document.activeElement;
        if (
          !this.preview() &&
          (active === this.document.body ||
            active?.matches('[aria-keyshortcuts="PageUp"],[aria-keyshortcuts="PageDown"]'))
        )
          this.focus();
      }
      return;
    }
    if (this.independent()) return;
    if (message.event === 'audioState') {
      clearTimeout(this.deadline);
      const state = message.payload?.state;
      if (state === 'blocked' || state === 'playing' || state === 'muted' || state === 'silent') {
        this.soundChange.emit(state);
      }
      return;
    }
    if (message.event === 'hostPause') {
      this.pauseRequest.emit();
      return;
    }
    if (message.event === 'previous' || message.event === 'next') {
      if (this.preview() || this.suspended()) this.stay();
      else this.step.emit(message.event === 'next' ? 1 : -1);
      return;
    }
    // A result or completion may already be in flight when the user opens comments.
    if (this.suspended() && message.event !== 'completed' && message.event !== 'result') return;
    switch (message.event) {
      case 'replay':
        if (this.state() === 'completed') this.restart();
        return;
      case 'started':
        if (this.state() !== 'ready') return;
        this.setState('started');
        this.clock.reset(!this.suspended());
        return;
      case 'result':
      case 'completed': {
        const outcome = message.payload?.outcome;
        if (
          this.state() === 'completed' ||
          (outcome !== 'won' && outcome !== 'lost' && outcome !== 'timeout') ||
          (this.result && this.result.outcome !== outcome)
        )
          return;
        const round = this.result ?? { outcome, seconds: this.clock.seconds };
        // The first outcome commits the win. The work remains playable during its
        // own celebration, including swipe, pause and sound controls.
        if (
          !this.result &&
          outcome === 'won' &&
          session.launch.canSave &&
          session.owner &&
          !this.preview() &&
          !this.recording
        )
          this.recordWin(session);
        if (message.event === 'completed') this.finish(round);
        else if (!this.result) {
          this.result = { ...round, remaining: 5000 };
          this.syncResultTimer();
        }
      }
    }
  }

  private clearResult(): void {
    clearTimeout(this.result?.timer);
    this.result = undefined;
  }

  private syncResultTimer(): void {
    const result = this.result;
    if (!result || this.state() === 'completed') return;
    if (this.suspended()) {
      if (result.since !== undefined) {
        clearTimeout(result.timer);
        result.remaining = Math.max(0, result.remaining - (performance.now() - result.since));
        result.since = undefined;
      }
    } else if (result.since === undefined) {
      result.since = performance.now();
      result.timer = setTimeout(() => {
        if (this.result !== result || !this.session) return;
        result.since = undefined;
        result.remaining = 0;
        if (this.suspended()) return;
        // A work that never finished its celebration must not keep playing
        // behind the result or the next card.
        this.send('pause');
        this.finish(result);
      }, result.remaining);
    }
  }

  private finish({ outcome, seconds }: PreviewRound): void {
    // Keep the result available to the host until replay or teardown.
    clearTimeout(this.result?.timer);
    this.setState('completed');
    this.finished.emit({ outcome, seconds });
  }

  private recordWin(session: ActiveLaunch): void {
    // A deliberate swipe immediately after a win must not cancel its in-flight acknowledgment.
    this.recording = true;
    const path =
      session.path + '/launches/' + encodeURIComponent(session.launch.launchId) + '/complete';
    this.http
      .post<PreviewWin>(path, { outcome: 'won' }, inlineErrors())
      .pipe(timeout(15000))
      .subscribe({
        next: (result) => {
          if (session.owner !== this.auth.userId() || !result.completed) return;
          if (!this.life.destroyed) this.win.emit(result);
          if (result.firstWin && result.achievementId)
            this.toast.success($localize`Achievement unlocked!`);
        },
        error: () => {
          if (session.owner !== this.auth.userId()) return;
          if (session === this.session) this.recording = false;
          this.toast.warning($localize`This gamelet win couldn’t be saved. Play again to retry.`);
        },
      });
  }

  stay(): void {
    this.send('stay');
  }

  restart(): void {
    this.clearResult();
    if (this.state() === 'error' || !this.session) {
      this.relaunch();
      return;
    }
    this.setState('ready');
    this.clock.reset(!this.suspended());
    this.send('restart');
    this.focus();
  }

  focus(): void {
    this.focusWhen(() => !this.suspended() && !!this.session);
  }
}
