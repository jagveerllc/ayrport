import { HttpClient } from '@angular/common/http';
import { DOCUMENT, DestroyRef, Injectable, effect, inject, untracked } from '@angular/core';
import { Observable, Subscription, shareReplay, timeout } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { AuthService } from '@jagveerllc/platform/auth';
import { thumbnail } from '../works/work-media';
import type { ExplorePageResult } from './explore-card';
import { FeedChoice } from './feed-choice';
import { Instance } from '@/core/instance';
import { type Device, mayLoadAhead, PreviewLaunchService } from './preview-launch';

export const FIRST_PAGE = '/api/explore?limit=8';

/** How long the first cards are kept for a person who hasn't opened Explore yet. */
export const MAX_AGE = 90_000;

interface WarmPage {
  owner: string | null;
  /** What the person had chosen for it. */
  choice: string;
  started: number;
  page: Observable<ExplorePageResult>;
  pending: Subscription;
  artwork?: HTMLImageElement;
}

/** Keep one shuffle from Home or Works to Explore, never across viewers or unrelated pages. */
@Injectable()
export class ExploreWarmup {
  private readonly document = inject(DOCUMENT);
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly pool = inject(PreviewLaunchService);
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
    this.onHome = path === '/artifacts';
    if (this.onHome) this.refresh();
    else if (path !== '/explore') this.discard();
  }

  private eligible(): boolean {
    return (
      this.instance.publicAccess &&
      this.instance.lists &&
      !this.document.hidden &&
      !this.auth.loading() &&
      !this.auth.signingOut() &&
      mayLoadAhead(this.device)
    );
  }

  private refresh(): void {
    if (!this.eligible() || (this.warm && !this.current(this.warm))) this.discard();
    if (!this.onHome || !this.eligible()) return;
    if (this.warm) return;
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
          const first = items[0];
          if (!first || first.warmupAllowed === false || first.requiresAcknowledgement) return;
          if (first.cover?.public) {
            const art = this.document.createElement('img');
            art.fetchPriority = 'low';
            art.src = (first.cover.renditions.preview ?? thumbnail(first.cover)).url;
            cached.artwork = art;
          }
          this.pool.prepare(first, cached.owner);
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
    this.pool.prepare(null, null);
  }
}
