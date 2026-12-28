import { DOCUMENT } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import {
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { BrowserActions } from '@jagveerllc/platform/measurement';
import { Instance } from '@/core/instance';
import { Icon } from '@/shared/components/icon';
import { MediaSrcDirective } from '../games/game-media';
import { Player } from '../works/player';
import { type Work, duration } from '../works/works';
import type { GameletState } from './card-frame';
import type { GameletSound } from './gamelet-frame';

const BARS = 56;

/** A track's sample, or all of it where it has none, which plays by itself while its card is shown. */
@Component({
  selector: 'app-track-frame',
  imports: [Icon, MediaSrcDirective],
  host: { '(document:visibilitychange)': 'hidden.set(document.hidden)' },
  template: `
    @if (cover(); as image) {
      <img
        class="cover"
        [mediaPublic]="forEveryone()"
        [appMediaSrc]="image.previewUrl"
        [alt]="image.altText"
      />
    }
    <div class="wave" aria-hidden="true">
      @for (peak of peaks(); track $index) {
        <i
          [style.height.%]="6 + (peak / 255) * 94"
          [class.played]="$index < played() * peaks().length"
        ></i>
      }
    </div>
    <p class="clock">
      @if (work().clipUrl) {
        <span i18n>Sample</span>
      }
      <span>{{ clock(time()) }} / {{ clock(length()) }}</span>
    </p>
    @if (failed()) {
      <div class="absolute inset-0 grid place-content-center gap-4 bg-black/70 text-center">
        <p role="status" i18n>This recording couldn’t load.</p>
        <button type="button" class="btn btn-secondary mx-auto" (click)="restart()" i18n>
          Try again
        </button>
      </div>
    } @else if (blocked() && !paused()) {
      <div class="absolute inset-0 grid place-items-center bg-black/50">
        <button type="button" class="start" (click)="play()">
          <app-icon name="play" [size]="34" />
          <span class="sr-only" i18n>Play</span>
        </button>
      </div>
    }
  `,
  styles: `
    :host {
      position: absolute;
      inset: 0;
      display: grid;
      grid-template-rows: minmax(0, 1fr) clamp(2.5rem, 14cqh, 6rem) auto;
      justify-items: center;
      gap: 0.75rem;
      padding: 1rem 1rem 0.75rem;
      background: var(--title, transparent);
      color: var(--title-words, inherit);
    }
    .cover {
      min-height: 0;
      height: 100%;
      max-width: 100%;
      aspect-ratio: 1;
      object-fit: cover;
      align-self: center;
    }
    /* A card that is higher than it is wide. */
    @container (max-aspect-ratio: 4 / 5) {
      .cover {
        height: auto;
        width: 100%;
      }
    }
    .start {
      display: grid;
      place-items: center;
      width: 5.5rem;
      height: 5.5rem;
      border-radius: 50%;
      background: var(--accent);
      color: var(--on-accent);
    }
    .wave {
      grid-row: 2;
      display: flex;
      align-items: center;
      gap: 2px;
      width: min(100%, 30rem);
      height: 100%;
    }
    .wave i {
      flex: 1;
      min-width: 1px;
      border-radius: 2rem;
      background: currentColor;
      opacity: 0.25;
    }
    .wave .played {
      opacity: 1;
    }
    .clock {
      display: flex;
      gap: 0.75rem;
      font-size: 0.875rem;
      font-weight: 600;
      font-variant-numeric: tabular-nums;
    }
    @media (forced-colors: active) {
      .wave .played {
        background: Highlight;
      }
    }
  `,
})
export class TrackFrame {
  readonly work = input.required<Work>();
  readonly cover = input<{ previewUrl: string; altText: string }>();
  readonly forEveryone = input(false);
  protected readonly failed = signal(false);
  readonly paused = input(false);
  readonly muted = input(false);
  readonly stateChange = output<GameletState>();
  readonly soundChange = output<GameletSound>();
  /** The person started something else to listen to. */
  readonly pauseRequest = output<void>();

  protected readonly document = inject(DOCUMENT);
  private readonly http = inject(HttpClient);
  private readonly browserActions = inject(BrowserActions);
  private readonly player = inject(Player);
  private readonly publicAccess = inject(Instance).publicAccess;
  protected readonly hidden = signal(this.document.hidden);
  protected readonly time = signal(0);
  /** The browser wants a tap before it plays sound. */
  protected readonly blocked = signal(false);
  private readonly playing = signal(false);
  private readonly attempt = signal(0);
  private readonly suspended = computed(() => this.paused() || this.hidden());
  protected readonly clock = duration;
  /** There once it has a source. */
  private readonly audio = signal<HTMLAudioElement | undefined>(undefined);

  protected readonly length = computed(() => {
    const { clipUrl, edition } = this.work();
    return (clipUrl ? edition.clipDurationSeconds : edition.durationSeconds) ?? 0;
  });
  protected readonly played = computed(() => this.time() / (this.length() || 1));
  /** The sample's part of the track's waveform, drawn finer than it was measured. */
  protected readonly peaks = computed(() => {
    const { clipUrl, edition } = this.work();
    const { waveform, durationSeconds, clipStartSeconds = 0 } = edition;
    if (!waveform?.length) return [];
    const last = waveform.length - 1;
    const perSecond = clipUrl && durationSeconds ? last / durationSeconds : 0;
    const from = clipStartSeconds * perSecond;
    const width = perSecond ? this.length() * perSecond : last;
    return Array.from({ length: BARS }, (_, bar) => {
      const at = Math.min(from + (bar / (BARS - 1)) * width, last);
      const before = Math.floor(at);
      const next = waveform[Math.min(before + 1, last)];
      return waveform[before] + (next - waveform[before]) * (at - before);
    });
  });

  constructor() {
    effect((cleanup) => {
      const { clipUrl, audioUrl } = this.work();
      this.attempt();
      const url = clipUrl ?? audioUrl;
      this.failed.set(!url);
      this.blocked.set(false);
      this.playing.set(false);
      untracked(() => {
        this.time.set(0);
        this.stateChange.emit(url ? 'loading' : 'error');
      });
      if (url) cleanup(this.open(url));
    });
    effect(() => {
      const audio = this.audio();
      const suspended = this.suspended();
      if (!audio) return;
      audio.muted = this.muted();
      if (suspended) audio.pause();
      else if (!audio.ended) untracked(() => this.play());
    });
    effect(() => {
      if (this.player.playing() && untracked(this.playing)) this.pauseRequest.emit();
    });
  }

  /** Loads the sound. Returns what stops it. */
  private open(url: string): () => void {
    const audio = new Audio();
    let started = false;
    audio.onplaying = () => {
      if (!started) this.browserActions.count('music_played');
      started = true;
      this.blocked.set(false);
      this.playing.set(true);
      this.stateChange.emit('started');
      this.soundChange.emit('playing');
    };
    audio.onpause = () => this.playing.set(false);
    audio.ontimeupdate = () => this.time.set(audio.currentTime);
    audio.onended = () => this.stateChange.emit('completed');
    const fail = () => {
      this.failed.set(true);
      this.blocked.set(false);
      this.playing.set(false);
      this.stateChange.emit('error');
    };
    audio.onerror = fail;
    let object = '';
    const start = (source: string) => {
      audio.src = source;
      this.audio.set(audio);
    };
    // Public titles need no token, and then the browser asks only for the part that it plays.
    const direct = this.publicAccess && this.forEveryone();
    const request = direct
      ? undefined
      : this.http.get(url, { ...inlineErrors(), responseType: 'blob' }).subscribe({
          next: (blob) => start((object = URL.createObjectURL(blob))),
          error: fail,
        });
    if (direct) start(url);
    return () => {
      request?.unsubscribe();
      audio.onplaying = audio.onpause = audio.ontimeupdate = audio.onended = audio.onerror = null;
      audio.pause();
      audio.removeAttribute('src');
      audio.load();
      if (object) URL.revokeObjectURL(object);
      this.audio.set(undefined);
      this.playing.set(false);
      this.blocked.set(false);
    };
  }

  protected play(): void {
    const audio = this.audio();
    if (!audio) return;
    // Only one thing plays at a time.
    if (this.player.playing()) void this.player.toggle();
    void audio.play().catch((error: unknown) => {
      if (audio !== this.audio() || (error as Error).name !== 'NotAllowedError') return;
      this.blocked.set(true);
      this.stateChange.emit('ready');
      this.soundChange.emit('blocked');
    });
  }

  /** From the start again, also after it couldn't be loaded. */
  restart(): void {
    const audio = this.audio();
    if (this.failed() || !audio || audio.error) {
      this.attempt.update((n) => n + 1);
      return;
    }
    audio.currentTime = 0;
    this.time.set(0);
    this.play();
  }
}
