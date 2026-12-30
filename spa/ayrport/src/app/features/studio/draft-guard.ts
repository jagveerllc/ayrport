import { inject } from '@angular/core';
import type { CanDeactivateFn } from '@angular/router';
import { UnsavedChanges } from '@jagveerllc/platform/ui';

/** A page that keeps what is written on it as a draft. */
export interface DraftPage {
  saveDraft(): Promise<void>;
}

/** Leaving saves the draft first, and asks only about what is still unsaved then. */
export const draftGuard: CanDeactivateFn<DraftPage> = (page) => {
  const changes = inject(UnsavedChanges);
  return page.saveDraft().then(() => changes.confirmLeave());
};
