/**
 * Browser snapshots keep the outgoing game's actual pixels without keeping its
 * iframe alive. Only the deck participates, leaving the header still and usable.
 */
export class FeedSlide {
  private running?: ViewTransition;
  private stopFallback?: () => void;
  pending = false;

  constructor(
    private readonly document: Document,
    private readonly reducedMotion: () => boolean
  ) {}

  cancel(): void {
    this.stopFallback?.();
    if (this.running) {
      this.running.skipTransition();
      delete this.document.documentElement.dataset['exploreSlide'];
      this.running = undefined;
    }
    this.pending = false;
  }

  change(deck: HTMLElement, step: 1 | -1, commit: () => void): void {
    this.cancel();
    const doc = this.document;
    if (doc.hidden || this.reducedMotion()) {
      commit();
      return;
    }
    if (!doc.startViewTransition) {
      this.slidePoster(deck, step, commit);
      return;
    }
    const root = doc.documentElement;
    root.dataset['exploreSlide'] = step > 0 ? 'up' : 'down';
    this.pending = true;
    const slide = doc.startViewTransition(() => {
      if (this.running !== slide) return;
      this.pending = false;
      commit();
    });
    this.running = slide;
    // A second input may supersede a transition before the snapshot is ready.
    void slide.ready.catch(() => {});
    void slide.finished.finally(() => {
      if (this.running === slide) {
        delete root.dataset['exploreSlide'];
        this.running = undefined;
        this.pending = false;
      }
    });
  }

  /** Older browsers can slide a static poster. Never connect a copy of the game. */
  private slidePoster(deck: HTMLElement, step: number, commit: () => void): void {
    if (!deck.animate) return commit();
    const poster = deck.cloneNode(true) as HTMLElement;
    for (const frame of poster.querySelectorAll('app-gamelet-frame,app-excerpt-frame,iframe'))
      frame.remove();
    for (const node of [poster, ...poster.querySelectorAll('[data-testid]')])
      node.removeAttribute('data-testid');
    poster.inert = true;
    poster.setAttribute('aria-hidden', 'true');
    poster.style.position = 'absolute';
    poster.style.inset = '0';
    deck.after(poster);
    commit();
    const options = { duration: 320, easing: 'cubic-bezier(.26,.7,.2,1)' };
    const shift = (direction: number) => 'translateY(' + direction * 100 + '%)';
    const exit = poster.animate({ transform: [shift(0), shift(-step)] }, options);
    const enter = deck.animate({ transform: [shift(step), shift(0)] }, options);
    this.stopFallback = () => {
      exit.cancel();
      enter.cancel();
      poster.remove();
      this.stopFallback = undefined;
    };
    enter.onfinish = this.stopFallback;
  }
}
