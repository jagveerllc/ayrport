import { HttpClient } from '@angular/common/http';
import { DOCUMENT, DestroyRef, Injectable, effect, inject, untracked } from '@angular/core';
import { Observable, Subscription, shareReplay, timeout } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { AuthService } from '@jagveerllc/platform/auth';
import { thumbnail } from '../games/game-media';
import { type ExplorePageResult, isGame } from './explore-card';
import { FeedChoice } from './feed-choice';
import { Instance } from '@/core/instance';
import {
  canMoveFrame,
  type Device,
  GameletLaunchService,
  MAX_AGE,
  warmCount,
} from './gamelet-launch';

export const FIRST_PAGE = '/api/explore?limit=8';

/** How many games the feed gets ready ahead of time: only the next one where data is likely to cost. */
export function feedWarmCount(device: Device): number {
  const net = device.connection;
  if (net?.metered) return 0;
  return Math.min(net?.type === 'cellular' ? 1 : 3, warmCount(device));
}

interface WarmPage {
  owner: string | null;
  /** What the person had chosen for it. */
  choice: string;
  started: number;
  page: Observable<ExplorePageResult>;
  pending: Subscription;
  artwork?: HTMLImageElement;
}

/** Keep one shuffle from Home or Games to Explore, never across viewers or unrelated pages. */
@Injectable()
export class ExploreWarmup {
  private readonly document = inject(DOCUMENT);
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly pool = inject(GameletLaunchService);
  private readonly device: Device = this.document.defaultView?.navigator ?? {};
  private readonly instance = inject(Instance);
  private readonly choice = inject(FeedChoice);
  private onHome = false;
  private warm?: WarmPage;

  constructor() {
    const window = this.document.defaultView;
    const net = this.device.connection;
    const update = () => this.refresh();
    this.document.addEventListener('visibilitychange', update);
    net?.addEventListener?.('change', update);
    window?.addEventListener('online', update);
    window?.addEventListener('offline', update);
    effect(() => {
      this.auth.userId();
      this.auth.loading();
      this.auth.signingOut();
      untracked(update);
    });
    inject(DestroyRef).onDestroy(() => {
      this.document.removeEventListener('visibilitychange', update);
      net?.removeEventListener?.('change', update);
      window?.removeEventListener('online', update);
      window?.removeEventListener('offline', update);
      this.discard();
    });
  }

  navigate(url: string): void {
    const path = url.split(/[?#]/)[0];
    this.onHome = path === '/games' || path === '/';
    if (this.onHome) this.refresh();
    else if (path !== '/explore') this.discard();
  }

  private eligible(): boolean {
    return (
      this.instance.publicAccess &&
      this.instance.explored.length > 0 &&
      !this.document.hidden &&
      !this.auth.loading() &&
      !this.auth.signingOut() &&
      feedWarmCount(this.device) > 0
    );
  }

  private canWarmPackage(): boolean {
    const net = this.device.connection;
    return (
      !net?.metered &&
      net?.type !== 'cellular' &&
      net?.effectiveType !== '3g' &&
      canMoveFrame(this.document.body)
    );
  }

  private refresh(): void {
    if (!this.eligible() || (this.warm && !this.current(this.warm))) this.discard();
    if (!this.onHome || !this.eligible()) return;
    if (this.warm) {
      if (!this.canWarmPackage()) this.pool.prepare([], null);
      return;
    }
    // NavigationEnd follows catalog initialization. Do not block its rendering or compete for priority.
    const cached: WarmPage = {
      owner: this.auth.userId(),
      choice: this.choice.query(),
      started: Date.now(),
      page: this.http
        .get<ExplorePageResult>(FIRST_PAGE + this.choice.query(), {
          ...inlineErrors(),
          priority: 'low',
        })
        .pipe(timeout(12000), shareReplay({ refCount: true, bufferSize: 1 })),
      pending: new Subscription(),
    };
    this.warm = cached;
    const expiry = setTimeout(() => this.discard(), MAX_AGE);
    cached.pending.add(() => clearTimeout(expiry));
    cached.pending.add(
      cached.page.subscribe({
        next: ({ items }) => {
          if (cached !== this.warm || !this.current(cached) || !this.eligible()) return;
          const ready = items.filter((card) => card.warmupAllowed !== false);
          const first = items[0];
          if (
            (first?.kind === 'game' || first?.kind === 'story') &&
            first.cover?.public &&
            ready.includes(first)
          ) {
            const art = this.document.createElement('img');
            art.fetchPriority = 'low';
            art.src = (first.cover.renditions.preview ?? thumbnail(first.cover)).url;
            cached.artwork = art;
          }
          // Also when a poem comes before it: the feed is there sooner than a game has loaded.
          const next = ready.find(isGame);
          if (next && this.canWarmPackage()) this.pool.prepare([next], cached.owner);
        },
        error: () => this.discard(),
      })
    );
  }

  private current(page: WarmPage): boolean {
    return page.owner === this.auth.userId() && page.choice === this.choice.query();
  }

  /** Subscribe before dropping our own subscription, including when the first page is in flight. */
  take(): Observable<ExplorePageResult> | null {
    const cached = this.warm;
    this.onHome = false;
    if (
      !cached ||
      !this.current(cached) ||
      !this.eligible() ||
      Date.now() - cached.started >= MAX_AGE
    ) {
      this.discard();
      return null;
    }
    this.warm = undefined;
    return new Observable((observer) => {
      const sub = cached.page.subscribe(observer);
      cached.pending.unsubscribe();
      return () => sub.unsubscribe();
    });
  }

  discard(): void {
    this.warm?.pending.unsubscribe();
    this.warm?.artwork?.removeAttribute('src');
    this.warm = undefined;
    this.pool.prepare([], null);
  }
}
