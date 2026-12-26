import { DOCUMENT, Injectable, OnDestroy, computed, inject, signal } from '@angular/core';

/**
 * The player over the whole screen, or over the whole window where the Fullscreen API is missing (iPhone Safari) or the
 * browser refused it. The page behind stops scrolling until that ends.
 */
@Injectable()
export class PlayerScreen implements OnDestroy {
  private readonly document = inject(DOCUMENT);
  readonly fullscreen = signal(false);
  readonly maximized = signal(false);
  readonly filled = computed(() => this.fullscreen() || this.maximized());
  readonly error = signal('');
  private surface?: HTMLElement;
  private readonly changed = () => this.fullscreen.set(this.isFullscreen());

  constructor() {
    this.document.addEventListener('fullscreenchange', this.changed);
  }

  /** `wanted` is asked again once the browser answered: the play may have ended meanwhile. */
  async enter(surface: HTMLElement, wanted: () => boolean): Promise<void> {
    this.surface = surface;
    this.error.set('');
    if (typeof surface.requestFullscreen !== 'function') return this.maximize(true);
    try {
      await surface.requestFullscreen();
    } catch {
      if (wanted()) this.maximize(true);
      return;
    }
    if (!wanted()) await this.leave();
  }

  async leave(): Promise<void> {
    this.maximize(false);
    if (!this.isFullscreen()) return;
    try {
      await this.document.exitFullscreen();
    } catch {
      this.error.set($localize`Press Esc to leave fullscreen.`);
    }
  }

  ngOnDestroy(): void {
    void this.leave();
    this.document.removeEventListener('fullscreenchange', this.changed);
  }

  private isFullscreen(): boolean {
    return !!this.surface && this.document.fullscreenElement === this.surface;
  }

  private maximize(maximized: boolean): void {
    this.maximized.set(maximized);
    this.document.documentElement.classList.toggle('player-maximized', maximized);
  }
}
