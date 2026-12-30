import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { inlineErrors } from '@jagveerllc/platform/http';
import { Preferences } from '@jagveerllc/platform/preferences';
import { type Observable, timeout } from 'rxjs';
import { Instance } from '@/core/instance';
import {
  FEED_ORDER,
  FEED_ORDERS,
  type FeedOrder,
  ONLY_FOLLOWED,
  SHOW_MATURE,
  SHOW_SEEN,
  SHOW_WON,
} from '@/core/preferences';

/** What this person chose for their Explore: its order, the kinds of titles, and what it leaves out. */
@Injectable({ providedIn: 'root' })
export class FeedChoice {
  private readonly http = inject(HttpClient);
  private readonly preferences = inject(Preferences);
  private readonly signedIn = inject(AuthService).isAuthenticated;
  /** The kinds there are to choose from. */
  readonly all = inject(Instance).explored;
  private readonly wanted = this.preferences.value(FEED_ORDER);
  private readonly seen = this.preferences.value(SHOW_SEEN);
  private readonly won = this.preferences.value(SHOW_WON);
  private readonly mature = this.preferences.value(SHOW_MATURE);
  private readonly followed = this.preferences.value(ONLY_FOLLOWED);

  /** A visitor has nothing that a feed could go by. */
  readonly orders = computed<readonly FeedOrder[]>(() =>
    this.signedIn() ? FEED_ORDERS : FEED_ORDERS.filter((order) => order !== 'personalized')
  );
  readonly order = computed(() =>
    this.orders().includes(this.wanted()) ? this.wanted() : FEED_ORDERS[0]
  );
  readonly hidesSeen = computed(() => this.signedIn() && !this.seen());
  readonly onlyFollowed = computed(() => this.signedIn() && this.followed());

  /** What the feed's address says about all of it: nothing for a person who changed nothing. */
  readonly query = computed(() => {
    const hide = [this.hidesSeen() && 'seen', this.signedIn() && !this.won() && 'won'];
    return [
      this.order() !== FEED_ORDERS[0] && 'sort=' + this.order(),
      this.mature() && 'includeMature=true',
      this.onlyFollowed() && 'following=true',
      hide.some(Boolean) && 'hide=' + hide.filter(Boolean).join(','),
    ]
      .filter(Boolean)
      .map((part) => '&' + part)
      .join('');
  });

  /** Forgets every card that the person has seen. */
  startOver(): Observable<unknown> {
    return this.http.delete('/api/explore/seen', inlineErrors()).pipe(timeout(12000));
  }

  markSeen(card: string): Observable<unknown> {
    return this.http.put(`/api/explore/seen/${encodeURIComponent(card)}`, null, inlineErrors());
  }
}
