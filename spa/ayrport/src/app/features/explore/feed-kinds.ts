import { Injectable, computed, inject } from '@angular/core';
import { Preferences } from '@jagveerllc/platform/preferences';
import type { PublicationKind } from '@/api/types';
import { Instance } from '@/core/instance';
import { HIDDEN_KINDS } from '@/core/preferences';

/** The kinds of titles in this person's Explore: all that the instance has there, but for those they turned off. */
@Injectable({ providedIn: 'root' })
export class FeedKinds {
  private readonly preferences = inject(Preferences);
  /** What there is to choose from. */
  readonly all = inject(Instance).explored;
  private readonly hidden = this.preferences.value(HIDDEN_KINDS);

  /** Never none: someone who left nothing that this instance has sees everything. */
  readonly shown = computed<readonly PublicationKind[]>(() => {
    const kinds = this.all.map(({ kind }) => kind);
    const shown = kinds.filter((kind) => !this.hidden().includes(kind));
    return shown.length ? shown : kinds;
  });

  /** What the feed's address says about them: nothing while all are shown. */
  readonly query = computed(() =>
    this.shown().length < this.all.length ? '&kinds=' + this.shown().join(',') : ''
  );

  show(kind: PublicationKind, on: boolean): void {
    const shown = this.shown().filter((other) => other !== kind);
    if (on) shown.push(kind);
    if (!shown.length) return;
    const hidden = this.all.map((medium) => medium.kind).filter((k) => !shown.includes(k));
    void this.preferences.set(HIDDEN_KINDS, hidden);
  }
}
