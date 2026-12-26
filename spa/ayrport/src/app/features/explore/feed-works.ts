import { HttpClient } from '@angular/common/http';
import { Injectable, OnDestroy, inject, signal } from '@angular/core';
import { type Subscription, timeout } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { Work } from '../works/works';
import { type ExploreCard, isWork } from './explore-card';

/** The poems, graphics and tracks around the card that is shown, each loaded while the one before it is. */
@Injectable()
export class FeedWorks implements OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly requests = new Map<string, Subscription>();
  private readonly works = signal<ReadonlyMap<string, Work | null>>(new Map());

  /** What the card is of: undefined while it loads, null when it couldn't be. */
  of(card: ExploreCard): Work | null | undefined {
    return this.works().get(card.gameId);
  }

  /** Loads these and forgets all others. */
  keep(cards: ExploreCard[]): void {
    const ids = cards.filter(isWork).map((card) => card.gameId);
    for (const id of this.requests.keys()) if (!ids.includes(id)) this.forget(id);
    for (const id of ids) if (!this.requests.has(id)) this.load(id);
  }

  retry(card: ExploreCard): void {
    this.forget(card.gameId);
    this.load(card.gameId);
  }

  ngOnDestroy(): void {
    this.keep([]);
  }

  private load(id: string): void {
    const settle = (work: Work | null) =>
      this.works.update((works) => new Map(works).set(id, work));
    this.requests.set(
      id,
      this.http
        .get<Work>('/api/works/' + encodeURIComponent(id), inlineErrors())
        .pipe(timeout(15000))
        .subscribe({ next: settle, error: () => settle(null) })
    );
  }

  private forget(id: string): void {
    this.requests.get(id)?.unsubscribe();
    this.requests.delete(id);
    this.works.update((works) => new Map([...works].filter(([other]) => other !== id)));
  }
}
