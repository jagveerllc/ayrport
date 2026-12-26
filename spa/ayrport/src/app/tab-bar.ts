import { Component, computed, inject, input } from '@angular/core';
import { type IsActiveMatchOptions, RouterLink, RouterLinkActive } from '@angular/router';
import { PLATFORM_CONFIG } from '@jagveerllc/platform/config';
import { type NavItem, shownPages } from '@jagveerllc/platform/shell';

/** A picture for each page, by the first part of its address. Lines on a square of 24. */
const PICTURES: Record<string, string> = {
  works:
    'M5.1 3.5h3.8a1.6 1.6 0 0 1 1.6 1.6v3.8a1.6 1.6 0 0 1-1.6 1.6H5.1a1.6 1.6 0 0 1-1.6-1.6V5.1a1.6 1.6 0 0 1 1.6-1.6zM15.1 3.5h3.8a1.6 1.6 0 0 1 1.6 1.6v3.8a1.6 1.6 0 0 1-1.6 1.6h-3.8a1.6 1.6 0 0 1-1.6-1.6V5.1a1.6 1.6 0 0 1 1.6-1.6zM5.1 13.5h3.8a1.6 1.6 0 0 1 1.6 1.6v3.8a1.6 1.6 0 0 1-1.6 1.6H5.1a1.6 1.6 0 0 1-1.6-1.6v-3.8a1.6 1.6 0 0 1 1.6-1.6zM15.1 13.5h3.8a1.6 1.6 0 0 1 1.6 1.6v3.8a1.6 1.6 0 0 1-1.6 1.6h-3.8a1.6 1.6 0 0 1-1.6-1.6v-3.8a1.6 1.6 0 0 1 1.6-1.6z',
  collections: 'M5 4v16M10 4v16M14.2 4.8l3.9-1L22 19l-3.9 1z',
  explore: 'M20.8 12a8.8 8.8 0 1 1-17.6 0a8.8 8.8 0 0 1 17.6 0zM15.6 8.4l-2 5.2-5.2 2 2-5.2z',
  studio:
    'M12 5H6.5A2.5 2.5 0 0 0 4 7.5v10A2.5 2.5 0 0 0 6.5 20h10a2.5 2.5 0 0 0 2.5-2.5V12M10 14l.7-3L18.5 3.2a1.4 1.4 0 0 1 2 0l.3.3a1.4 1.4 0 0 1 0 2L13 13.3z',
  games:
    'M7.5 7h9a5 5 0 0 1 4.9 6l-.7 3.6a2.3 2.3 0 0 1-4 1.1L14.5 15h-5l-2.2 2.7a2.3 2.3 0 0 1-4-1.1L2.6 13a5 5 0 0 1 4.9-6zM8.5 9.5v3M7 11h3M15.5 11h.01',
  stories:
    'M12 6.5C10 5 7 4.5 3.5 4.5v13c3.5 0 6.5.5 8.5 2 2-1.5 5-2 8.5-2v-13C17 4.5 14 5 12 6.5zm0 0v13',
};
const HOME = 'M4 10.7 12 4l8 6.7V19a1.4 1.4 0 0 1-1.4 1.4H15v-5.4H9v5.4H5.4A1.4 1.4 0 0 1 4 19z';
const HOME_OPEN =
  'M11.1 3.4 3.4 9.9a1.2 1.2 0 0 0-.4.9V20a1.4 1.4 0 0 0 1.4 1.4h4.1a.6.6 0 0 0 .6-.6v-4.6c0-.4.3-.7.7-.7h4.4c.4 0 .7.3.7.7v4.6c0 .3.3.6.6.6h4.1A1.4 1.4 0 0 0 21 20v-9.2a1.2 1.2 0 0 0-.4-.9l-7.7-6.5a1.4 1.4 0 0 0-1.8 0z';

/** The page itself, whatever is behind the `?` of its address. */
const EXACT: IsActiveMatchOptions = {
  paths: 'exact',
  queryParams: 'ignored',
  matrixParams: 'ignored',
  fragment: 'ignored',
};

/** The pages of the bar on top, at the lower edge of a phone or a tablet, where a thumb reaches them. */
@Component({
  selector: 'app-tab-bar',
  imports: [RouterLink, RouterLinkActive],
  template: `
    <nav aria-label="Main" i18n-aria-label data-testid="tab-bar">
      @for (item of items(); track item.label) {
        <a
          [routerLink]="item.link"
          [routerLinkActiveOptions]="item.exact ? exact : { exact: false }"
          routerLinkActive="open"
          ariaCurrentWhenActive="page"
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            @if (item.link === '/') {
              <path class="closed" [attr.d]="home" />
              <path class="solid" [attr.d]="homeOpen" />
            } @else {
              <path [attr.d]="item.picture" />
            }
          </svg>
          <span>{{ item.label }}</span>
        </a>
      }
    </nav>
  `,
  styles: `
    :host {
      display: none;
    }
    /* Not on a phone on its side, which has no height to spare. The menu on top has the pages there (look.css). */
    @media (max-width: 63.99rem) and (orientation: portrait),
      (max-width: 63.99rem) and (min-height: 35.01rem) {
      :host {
        display: block;
      }
    }
    nav {
      position: fixed;
      inset: auto 0 0;
      z-index: 35;
      display: flex;
      justify-content: center;
      height: calc(var(--tabbar) + env(safe-area-inset-bottom));
      padding: 0.375rem 0.25rem calc(0.375rem + env(safe-area-inset-bottom));
      border-top: 1px solid var(--color-line);
      background: var(--color-canvas);
    }
    a {
      display: flex;
      flex: 1 1 0;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 0.25rem;
      min-width: 0;
      max-width: 8rem;
      border-radius: 0.75rem;
      color: var(--color-fg-3);
      font-size: 0.6875rem;
      font-weight: 500;
      line-height: 1.2;
    }
    a:hover {
      color: var(--color-fg);
    }
    a.open {
      color: var(--tab-open);
    }
    a > span {
      max-width: 100%;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    svg {
      width: 1.5rem;
      height: 1.5rem;
      fill: none;
      stroke: currentColor;
      stroke-width: 1.8;
      stroke-linecap: round;
      stroke-linejoin: round;
    }
    .solid {
      fill: currentColor;
      stroke: none;
    }
    a.open .closed,
    a:not(.open) .solid {
      display: none;
    }
    @media (forced-colors: active) {
      a.open {
        forced-color-adjust: none;
        background: Highlight;
        color: HighlightText;
      }
    }
    @media print {
      :host {
        display: none;
      }
    }
  `,
})
export class TabBar {
  private readonly config = inject(PLATFORM_CONFIG);
  readonly nav = input.required<readonly NavItem[]>();
  protected readonly exact = EXACT;
  protected readonly home = HOME;
  protected readonly homeOpen = HOME_OPEN;
  protected readonly items = computed(() =>
    shownPages(this.config, this.nav()).map((item) => ({
      ...item,
      picture:
        PICTURES[item.key ?? [item.link].flat().join('/').split('/')[1]] ?? PICTURES['works'],
    }))
  );
}
