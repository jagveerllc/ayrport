import { Component, OnDestroy, computed, input, output, signal } from '@angular/core';
import type { GameCard } from './game-card';
import { MediaSrcDirective } from './game-media';

/** Some older games report downloads but never send ready. Only dismiss the UI for a stalled report. */
const PROGRESS_IDLE_MS = 30_000;
/** A game that reports downloads but omits ready may already be playable. */
const DISMISS_DELAY_MS = 5_000;

/** What lies over a game until it is ready: that it is loading, how far, and its illustration while it starts. */
@Component({
  selector: 'app-player-cover',
  imports: [MediaSrcDirective],
  host: { class: 'contents' },
  template: `
    <!-- Load a single preview alongside the engine. The game's own download screen
         stays visible until the game reports 100% and the artwork is available. -->
    @if (progress() !== null && !dismissed() && illustration(); as art) {
      <div
        class="player-splash absolute z-10 overflow-hidden bg-black"
        [hidden]="!showingArtwork()"
        (mousedown)="$event.preventDefault()"
      >
        <img
          #artwork
          data-testid="game-illustration"
          [appMediaSrc]="(art.renditions.preview ?? art.renditions.full).url"
          [mediaPublic]="art.public"
          [mediaOptional]="true"
          alt=""
          draggable="false"
          decoding="async"
          (load)="artworkUrl.set(artwork.src)"
          (mediaError)="dismiss()"
        />
        @if (canDismiss()) {
          <button
            class="player-show-game btn btn-secondary"
            type="button"
            data-testid="show-game"
            (click)="dismiss()"
            i18n
          >
            Show game
          </button>
        }
      </div>
    }
    @if (loading()) {
      <div class="absolute inset-0 grid place-items-center" role="status">
        <div class="p-6 text-center">
          <img src="favicon.svg" alt="" width="40" height="40" class="mx-auto mb-4" />
          <p class="font-semibold" i18n>Starting your game…</p>
          @if (progress() !== null) {
            <div
              class="mx-auto mt-4 h-1.5 w-48 overflow-hidden rounded-full bg-surface-3"
              role="progressbar"
              aria-label="Loading the game"
              i18n-aria-label
              aria-valuemin="0"
              aria-valuemax="100"
              [attr.aria-valuenow]="percent()"
              data-testid="game-progress"
            >
              <div class="h-full rounded-full bg-accent" [style.width.%]="percent()"></div>
            </div>
          }
        </div>
      </div>
    } @else if (progress() === 1) {
      <div
        class="player-starting pointer-events-none absolute z-10"
        [class.player-starting-illustrated]="showingArtwork()"
        role="status"
        data-testid="game-starting"
      >
        @if (showingArtwork()) {
          <strong class="heavy">{{ game()?.title }}</strong>
        }
        <span class="inline-flex items-center gap-2 font-semibold">
          <span
            class="player-spinner spinner spinner-sm motion-reduce:animate-none"
            aria-hidden="true"
          ></span>
          <ng-container i18n>Starting your game…</ng-container>
        </span>
      </div>
    } @else if (progress() !== null) {
      <div
        class="player-progress pointer-events-none absolute inset-x-0 z-10 h-1 bg-surface-3"
        role="progressbar"
        aria-label="Loading the game"
        i18n-aria-label
        aria-valuemin="0"
        aria-valuemax="100"
        [attr.aria-valuenow]="percent()"
        data-testid="game-progress"
      >
        <div class="h-full" [style.width.%]="percent()"></div>
      </div>
    }
  `,
})
export class PlayerCover implements OnDestroy {
  readonly game = input<GameCard | null>(null);
  /** The page is still being prepared, before the game's own document is there. */
  readonly loading = input(false);
  readonly ready = input(false);
  /** The illustration is gone, and with it the button that may have had the focus. */
  readonly uncovered = output<void>();

  /** At 100% the game may still be compiling or building its first scene. */
  protected readonly progress = signal<number | null>(null);
  protected readonly percent = computed(() => Math.round((this.progress() ?? 0) * 100));
  protected readonly illustration = computed(() =>
    this.game()?.media?.gallery?.find((image) => image.kind === 'illustration')
  );
  protected readonly artworkUrl = signal('');
  protected readonly dismissed = signal(false);
  protected readonly canDismiss = signal(false);
  readonly showingArtwork = computed(
    () => this.ready() && this.progress() === 1 && !!this.artworkUrl() && !this.dismissed()
  );
  private idle?: ReturnType<typeof setTimeout>;
  private dismissing?: ReturnType<typeof setTimeout>;

  /** How much the game has downloaded, from 0 to 1. Null once it is ready, or when it is closed. */
  setProgress(fraction: number | null): void {
    clearTimeout(this.idle);
    clearTimeout(this.dismissing);
    if (fraction === null) this.clearArtwork();
    this.progress.set(fraction);
    if (fraction !== null) this.idle = setTimeout(() => this.setProgress(null), PROGRESS_IDLE_MS);
    if (fraction === 1 && this.illustration() && !this.dismissed())
      this.dismissing = setTimeout(() => this.canDismiss.set(true), DISMISS_DELAY_MS);
  }

  ngOnDestroy(): void {
    clearTimeout(this.idle);
    clearTimeout(this.dismissing);
  }

  protected dismiss(): void {
    // Dismissing the cover is not a ready signal. Keep the status and load timing intact.
    this.clearArtwork();
    this.dismissed.set(true);
  }

  private clearArtwork(): void {
    if (this.showingArtwork()) this.uncovered.emit();
    this.artworkUrl.set('');
    this.canDismiss.set(false);
  }
}
