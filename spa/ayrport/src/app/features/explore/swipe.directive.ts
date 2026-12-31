import { Directive, ElementRef, OnDestroy, inject, output } from '@angular/core';

/**
 * Owned by the host, outside of the interactive iframe. A vertical swipe can start on a
 * button without also clicking it. The work gets every gesture that starts on its canvas.
 */
@Directive({
  selector: '[appSwipe]',
  host: {
    '(pointerdown)': 'begin($event)',
    '(pointermove)': 'track($event)',
    '(pointerup)': 'end($event)',
    '(pointercancel)': 'cancel()',
    '(window:blur)': 'cancel()',
    '(wheel)': 'wheel($event)',
  },
})
export class SwipeDirective implements OnDestroy {
  readonly appSwipe = output<1 | -1>();
  private readonly element = inject(ElementRef<HTMLElement>).nativeElement;
  private start?: { id: number; x: number; y: number };
  private suppressClickUntil = 0;
  private wheelDistance = 0;
  private lastWheel = 0;
  private wheelCommitted = false;

  private readonly click = (event: MouseEvent) => {
    if (event.detail > 0 && event.timeStamp < this.suppressClickUntil) {
      event.stopImmediatePropagation();
      event.preventDefault();
    }
  };

  constructor() {
    this.element.addEventListener('click', this.click, true);
  }

  ngOnDestroy(): void {
    this.element.removeEventListener('click', this.click, true);
  }

  protected begin(event: PointerEvent): void {
    this.suppressClickUntil = 0;
    if (!event.isPrimary || event.button !== 0) {
      this.cancel();
      return;
    }
    this.start = { id: event.pointerId, x: event.clientX, y: event.clientY };
    const target = event.target;
    // Capture can be lost when a drag crosses a cross-origin iframe.
    this.element.classList.add('swiping');
    if (event.isTrusted && target instanceof Element) {
      const surface = target.closest('a,button') ?? this.element;
      surface.setPointerCapture(event.pointerId);
    }
  }

  protected track(event: PointerEvent): void {
    const from = this.start;
    if (from?.id !== event.pointerId) return;
    const dy = event.clientY - from.y;
    if (Math.abs(dy) <= Math.abs(event.clientX - from.x) * 1.3 || Math.abs(dy) < 5) return;
    const pull = Math.max(-44, Math.min(44, dy * 0.35));
    this.element.style.setProperty('--pull', pull + 'px');
  }

  protected cancel(): void {
    this.element.style.removeProperty('--pull');
    this.element.classList.remove('swiping');
    this.start = undefined;
  }

  protected end(event: PointerEvent): void {
    const from = this.start;
    this.cancel();
    if (from?.id !== event.pointerId) return;
    const dy = event.clientY - from.y;
    if (Math.abs(dy) < 42 || Math.abs(dy) <= Math.abs(event.clientX - from.x) * 1.3) return;
    this.suppressClickUntil = event.timeStamp + 500;
    this.appSwipe.emit(dy < 0 ? 1 : -1);
  }

  protected wheel(event: WheelEvent): void {
    if (
      event.ctrlKey ||
      event.metaKey ||
      event.shiftKey ||
      Math.abs(event.deltaX) > Math.abs(event.deltaY)
    )
      return;
    event.preventDefault();
    if (event.timeStamp - this.lastWheel > 180) {
      this.wheelDistance = 0;
      this.wheelCommitted = false;
    }
    this.lastWheel = event.timeStamp;
    if (this.wheelCommitted) return;
    this.wheelDistance +=
      event.deltaY * (event.deltaMode === 0 ? 1 : event.deltaMode === 1 ? 16 : 100);
    if (Math.abs(this.wheelDistance) < 42) return;
    this.wheelCommitted = true;
    this.appSwipe.emit(this.wheelDistance > 0 ? 1 : -1);
  }
}
