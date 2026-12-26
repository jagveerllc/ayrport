import { DestroyRef, type WritableSignal, inject, linkedSignal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationStart, Router } from '@angular/router';

/**
 * What stands in a search box, given what the list is searched for. It keeps what somebody typed while that is the same
 * search, so the space before the next word stays when typing pauses.
 */
export function typedSearch(q: () => string): WritableSignal<string> {
  return linkedSignal<string, string>({
    source: q,
    computation: (searched, typed) => (typed?.value.trim() === searched ? typed.value : searched),
  });
}

/** How long somebody stops typing before the list is searched, in milliseconds. */
const PAUSE = 300;

/**
 * Searches once typing pauses. Another search, any navigation or leaving the page drops one that still waits. Call it while
 * the page is created.
 */
export function typingPause(): { then(search: () => void): void; cancel(): void } {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const cancel = () => clearTimeout(timer);
  inject(DestroyRef).onDestroy(cancel);
  inject(Router)
    .events.pipe(takeUntilDestroyed())
    .subscribe((event) => {
      if (event instanceof NavigationStart) cancel();
    });
  return {
    cancel,
    then(search) {
      cancel();
      timer = setTimeout(search, PAUSE);
    },
  };
}
