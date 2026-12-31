import { DOCUMENT } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  ElementRef,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { ToastService } from '@jagveerllc/platform/ui';
import { timeout } from 'rxjs';
import { reportLaunch } from '@/core/work/launch';
import { PreviewLaunchService } from './preview-launch';
import type { PreviewRun } from './preview-run';
import { RoundClock } from './round-clock';

export type PreviewState = 'loading' | 'ready' | 'completed' | 'error';
/** A challenge is won or lost. An excerpt is only completed. */
export type PreviewOutcome = 'won' | 'lost' | 'completed';
/** How a preview ended, and after how many seconds. */
export interface PreviewRound {
  outcome: PreviewOutcome;
  seconds: number;
}

export interface PreviewWin {
  previewId: string;
  completed: boolean;
  firstWin: boolean;
}

/** A work says that it is over before it has shown how it went. */
const ENDING = 1800;

/** One preview in an isolated frame of its own. Nothing of the person or their progress reaches it. */
@Component({
  selector: 'app-preview-frame',
  host: {
    class: 'relative block h-full w-full overflow-hidden',
    '(document:visibilitychange)': 'visibilityChanged()',
  },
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
        <p role="status" i18n>This preview couldn’t load.</p>
        <button type="button" class="btn btn-secondary" (click)="restart()" i18n>Try again</button>
      </div>
    } @else if (state() === 'loading') {
      <div class="pointer-events-none absolute inset-x-0 bottom-6 flex justify-center">
        <div
          aria-hidden="true"
          class="flex items-center gap-3 rounded-full border border-white/15 bg-black/70 px-4 py-2 text-sm font-medium text-white"
        >
          <span class="spinner"></span>
          @if (run()?.progress(); as amount) {
            <progress class="h-1.5 w-28 accent-sky-300" [value]="amount" max="1"></progress>
            <span>{{ percent(amount) }}%</span>
          } @else {
            <ng-container i18n>Starting…</ng-container>
          }
        </div>
        <!-- Said once, and not again for each step. -->
        <span class="sr-only" role="status" i18n
          >Loading <span [attr.lang]="language()">{{ title() }}</span></span
        >
      </div>
    }
  `,
})
export class PreviewFrameComponent {
  readonly workId = input.required<string>();
  /** Its id in the work's file. */
  readonly preview = input.required<string>();
  readonly title = input.required<string>();
  /** The title of the whole work, which names the frame. */
  readonly workTitle = input.required<string>();
  /** Of both titles. */
  readonly language = input<string | null>();
  /** A maker's own test. Nobody counts it, and it can't be won. */
  readonly test = input(false);
  /** Only in a test: the version to try. Without it, the active one. */
  readonly release = input<string>();
  readonly paused = input(false);
  readonly muted = input(true);
  readonly stateChange = output<PreviewState>();
  /** Whether the work has sound to turn on. */
  readonly audioAvailable = output<boolean>();
  readonly finished = output<PreviewRound>();
  readonly win = output<PreviewWin>();
  /**
   * The person went to another tab while it ran. It has to stay paused when they come back: a work can keep every key for
   * itself, and this is the way out of it (the format's rule ACC-7).
   */
  readonly left = output();

  private readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly launches = inject(PreviewLaunchService);
  private readonly toast = inject(ToastService);
  private readonly life = inject(DestroyRef);
  protected readonly document = inject(DOCUMENT);
  private readonly mount = viewChild.required<ElementRef<HTMLElement>>('mount');
  protected readonly hidden = signal(this.document.hidden);
  protected readonly state = signal<PreviewState>('loading');
  protected readonly run = signal<PreviewRun | null>(null);
  protected readonly suspended = computed(() => this.paused() || this.hidden());
  /** A round that is over doesn't go on behind its result. An excerpt can be looked at again. */
  private readonly still = computed(
    () => this.suspended() || (this.state() === 'completed' && this.run()?.end() !== 'completed')
  );
  protected readonly percent = (amount: number) => Math.floor(amount * 100);
  private readonly attempt = signal(0);
  /** A new frame whenever this changes. */
  private readonly destination = computed(() => ({
    open: {
      workId: this.workId(),
      preview: this.preview(),
      ...(this.test() && { test: true as const, release: this.release() }),
    },
    owner: this.auth.userId(),
    attempt: this.attempt(),
  }));
  private readonly clock = new RoundClock();
  private recorded = false;

  constructor() {
    effect((cleanup) => {
      const { open, owner } = this.destination();
      const mount = this.mount().nativeElement;
      const run = untracked(() => {
        this.recorded = false;
        this.setState('loading');
        return this.launches.open(open, owner, mount);
      });
      this.run.set(run);
      cleanup(() => {
        this.run.set(null);
        run.close();
      });
    });
    effect(() => {
      const run = this.run();
      const phase = run?.phase();
      untracked(() => {
        if (phase === 'ready') this.begin(run!);
        // What was loaded ahead can have waited too long. It starts anew once.
        else if (phase === 'failed' && run!.ahead) this.attempt.update((count) => count + 1);
        else if (phase === 'failed') this.setState('error');
      });
    });
    effect(() => {
      const run = this.run();
      const still = this.still();
      const state = this.state();
      if (!run) return;
      run.cover(still);
      run.sound(!this.muted());
      run.frame.title = this.workTitle();
      const language = this.language();
      if (language) run.frame.lang = language;
      run.frame.tabIndex = still || state === 'loading' ? -1 : 0;
      // Not while it loads: an engine focuses its own canvas then, which it can't in an inert frame.
      run.frame.inert = still && state !== 'loading';
      this.clock.run(!still && state === 'ready' && !run.end());
    });
    effect((cleanup) => {
      const run = this.run();
      const outcome = run?.end();
      if (!run || !outcome || this.state() !== 'ready') return;
      const round = { outcome, seconds: this.clock.seconds };
      untracked(() => outcome === 'won' && this.recordWin(run));
      if (this.suspended()) return;
      const timer = setTimeout(() => {
        this.setState('completed');
        this.finished.emit(round);
      }, ENDING);
      cleanup(() => clearTimeout(timer));
    });
  }

  protected visibilityChanged(): void {
    const { hidden } = this.document;
    const state = this.state();
    // One that has just ended is about to show its result, which holds it.
    const running = state === 'completed' || (state === 'ready' && !this.run()?.end());
    if (hidden && running && !this.still()) this.left.emit();
    this.hidden.set(hidden);
  }

  private setState(state: PreviewState): void {
    this.state.set(state);
    this.stateChange.emit(state);
  }

  private begin(run: PreviewRun): void {
    run.frame.classList.remove('work-starting');
    this.audioAvailable.emit(run.launch()?.contents.display?.sound !== 'none');
    this.clock.reset(!this.suspended());
    this.setState('ready');
    const active = this.document.activeElement;
    if (
      active === this.document.body ||
      active?.matches('[aria-keyshortcuts="PageUp"],[aria-keyshortcuts="PageDown"]')
    )
      this.focus();
  }

  private recordWin(run: PreviewRun): void {
    const launch = run.launch();
    const owner = this.auth.userId();
    if (this.recorded || !owner || !launch || this.test()) return;
    if (launch.preview?.mode !== 'challenge') return;
    this.recorded = true;
    // Somebody who goes on at once has won all the same.
    reportLaunch<PreviewWin>(this.http, this.workId(), launch, 'won')
      .pipe(timeout(15_000))
      .subscribe({
        next: (win) => {
          if (win.completed && owner === this.auth.userId() && !this.life.destroyed)
            this.win.emit(win);
        },
        error: () => {
          if (owner !== this.auth.userId()) return;
          if (run === this.run()) this.recorded = false;
          this.toast.warning($localize`This win couldn’t be saved. Play again to retry.`);
        },
      });
  }

  restart(): void {
    const run = this.run();
    if (!run?.again()) {
      this.attempt.update((count) => count + 1);
      return;
    }
    this.setState('loading');
    run.frame.dataset['testid'] = 'preview-frame';
  }

  /** Once the frame can be seen: browsers ignore focus() before that. */
  focus(): void {
    this.document.defaultView?.requestAnimationFrame(() => {
      // Firefox notices a moment later that the frame isn't inert any more.
      setTimeout(() => {
        if (!this.still()) this.run()?.frame.focus({ preventScroll: true });
      });
    });
  }
}
