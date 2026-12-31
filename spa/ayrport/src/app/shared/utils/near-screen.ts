import {
  DOCUMENT,
  DestroyRef,
  ElementRef,
  Injectable,
  type Signal,
  inject,
  signal,
} from '@angular/core';

/** How far outside the window something counts as near: half of the window's height, or of a shelf's width. */
const NEAR = '50%';

/** One observer for all of them. */
@Injectable({ providedIn: 'root' })
class NearScreen {
  private readonly waiting = new Map<Element, () => void>();
  private readonly observer = this.create(inject(DOCUMENT).defaultView);

  wait(element: Element, then: () => void): () => void {
    if (!this.observer) {
      then();
      return () => undefined;
    }
    this.waiting.set(element, then);
    this.observer.observe(element);
    return () => this.end(element);
  }

  private create(view: (Window & typeof globalThis) | null): IntersectionObserver | null {
    if (!view || !('IntersectionObserver' in view)) return null;
    return new view.IntersectionObserver(
      (entries) => {
        for (const { isIntersecting, target } of entries) {
          if (!isIntersecting) continue;
          this.waiting.get(target)?.();
          this.end(target);
        }
      },
      { rootMargin: `${NEAR} 0px`, scrollMargin: `0px ${NEAR}` }
    );
  }

  private end(element: Element): void {
    this.waiting.delete(element);
    this.observer?.unobserve(element);
  }
}

/**
 * Whether the component's or directive's element has come near the screen, for what it loads only then. A browser's own
 * `loading="lazy"` begins much earlier, and knows only pictures that need no sign-in.
 */
export function nearScreen(): Signal<boolean> {
  const near = signal(false);
  const element = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  inject(DestroyRef).onDestroy(inject(NearScreen).wait(element, () => near.set(true)));
  return near.asReadonly();
}
