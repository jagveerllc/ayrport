import { Component, DOCUMENT, ElementRef, OnDestroy, inject, output } from '@angular/core';
import { Icon } from '@/shared/components/icon';
import { takeFreeFocus } from '@/shared/utils/free-focus';

/** How a person with a keyboard gets out of a work that answers every key itself. */
export const wayOut = (): string =>
  $localize`With the keyboard, Shift+Tab leads out. If it keeps that key for itself, go to another tab and come back.`;

/**
 * What lies over a work that stands still, until the person goes on. Its frame is inert as long, but in Chrome a work can take the
 * focus from there all the same. One that does isn't drawn until then: that is what keeps it from the focus.
 */
@Component({
  selector: 'app-work-paused',
  imports: [Icon],
  host: {
    class: 'absolute inset-0 grid place-items-center overflow-y-auto bg-black/50 p-4 text-white',
    role: 'group',
    '[attr.aria-label]': 'name',
    'data-testid': 'work-paused',
    '(document:focusin)': 'focused($event.target)',
    '(window:blur)': 'later()',
    '(document:visibilitychange)': 'later()',
  },
  styles: `
    .resume {
      display: grid;
      place-items: center;
      width: 5.5rem;
      height: 5.5rem;
      border-radius: 50%;
      background: var(--accent);
      color: var(--on-accent);
    }
  `,
  template: `
    <div class="grid justify-items-center gap-4 text-center">
      <button type="button" class="resume" (click)="resumed.emit()">
        <app-icon name="play" [size]="34" />
        <span class="sr-only" i18n>Resume</span>
      </button>
      <p class="max-w-sm rounded-lg bg-black/75 px-3 py-2 text-sm pointer-coarse:sr-only">
        {{ wayOut }}
      </p>
    </div>
  `,
})
export class WorkPaused implements OnDestroy {
  readonly resumed = output();
  protected readonly name = $localize`Paused`;
  protected readonly wayOut = wayOut();

  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private taker?: HTMLIFrameElement;
  /** What had the focus last, such as the button or a dialog that was opened meanwhile. */
  private last?: HTMLElement;

  constructor() {
    takeFreeFocus(() => this.host.querySelector('button'));
  }

  protected focused(target: EventTarget | null): void {
    if (target instanceof HTMLElement && !(target instanceof HTMLIFrameElement)) this.last = target;
  }

  /** A focus that is set while the browser still moves it gets no keys. */
  protected later(): void {
    setTimeout(() => this.keepFocus());
  }

  private keepFocus(): void {
    const { activeElement } = this.document;
    if (!(activeElement instanceof HTMLIFrameElement) || !activeElement.inert) return;
    this.taker = activeElement;
    activeElement.style.display = 'none';
    (this.last ?? this.host.querySelector('button'))?.focus({ preventScroll: true });
  }

  ngOnDestroy(): void {
    this.taker?.style.removeProperty('display');
  }
}
