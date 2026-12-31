import { type Injector, afterNextRender } from '@angular/core';

/**
 * Once the page is drawn, puts the focus on what has just appeared, unless the person has it on something else: then it is on the
 * page or its <main>, where the layout leaves it, or in the frame of a work that can't have it any more.
 */
export function takeFreeFocus(target: () => HTMLElement | null, injector?: Injector): void {
  afterNextRender(
    () => {
      const element = target();
      if (element?.ownerDocument.activeElement?.matches('body, main, iframe'))
        element.focus({ preventScroll: true });
    },
    { injector }
  );
}
