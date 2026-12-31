import { DOCUMENT, Injectable, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router } from '@angular/router';
import { APP_CONFIG } from './instance';

/** The title's page, also for what is below it. */
const TITLE = /^\/(?:artifacts\/[^/?#]+|u\/[^/?#]+\/[^/?#]+)/;
const titleOf = (path: string | null) => TITLE.exec(path ?? '')?.[0];

/** What somebody is on, by its pointer and its screen. */
export function deviceOf(view: Window): 'phone' | 'tablet' | 'computer' {
  if (!view.matchMedia?.('(pointer: coarse)').matches) return 'computer';
  return Math.min(view.screen.width, view.screen.height) < 600 ? 'phone' : 'tablet';
}

/**
 * How the visitor first came to each title in this visit, for its creator's statistics: from Explore, from another page
 * here (`here`), from the card on another site (`embed`), from another site (its host), or by the address alone (`link`).
 * The frame around the pages creates it, so that it sees every page.
 */
@Injectable({ providedIn: 'root' })
export class Arrival {
  private readonly view = inject(DOCUMENT).defaultView;
  private readonly authority = inject(APP_CONFIG).signIn.authority;
  private readonly landing = this.land();
  private readonly sources = new Map<string, string>();

  constructor() {
    let previous: string | null = null;
    inject(Router)
      .events.pipe(takeUntilDestroyed())
      .subscribe((event) => {
        if (!(event instanceof NavigationEnd)) return;
        const path = event.urlAfterRedirects;
        // Signing in is a step on the way.
        if (/^\/(?:signin|auth\/callback)(?:[/?#]|$)/.test(path)) return;
        const title = titleOf(path);
        if (title && !this.sources.has(title)) {
          const here = previous?.startsWith('/explore') ? 'explore' : 'here';
          this.sources.set(title, previous === null ? this.landing : here);
        }
        previous = path;
      });
  }

  /** How the visitor came to the title with this page. */
  source(page: string): string {
    return this.sources.get(page) ?? 'here';
  }

  /** Where the visit began. Nothing is kept on the device, so one that signs in on the way counts as one by the address. */
  private land(): string {
    const { document, location } = this.view ?? {};
    try {
      const from = new URL(document!.referrer);
      if (this.authority && from.origin === new URL(this.authority).origin) return 'link';
      if (from.origin !== location!.origin) return from.hostname.replace(/^www\./, '');
      if (from.pathname.startsWith('/api/pages/')) return 'embed';
      return from.pathname.startsWith('/explore') ? 'explore' : 'here';
    } catch {
      // No referrer, or none that says more than nothing.
      return 'link';
    }
  }
}
