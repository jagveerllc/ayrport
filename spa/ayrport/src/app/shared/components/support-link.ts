import { Component, computed, inject, input } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { type Purchase, priceOf } from '@/shared/titles/buy';

/** The publisher's own page for tips or a shop, on the page of their title; nothing without one. */
@Component({
  selector: 'app-support-link',
  host: { class: 'block' },
  template: `
    @if (offer(); as offer) {
      <div class="mt-5">
        @if (auth.isAuthenticated()) {
          <a class="btn btn-secondary" [href]="offer.url" i18n>Tip the creator {{ offer.price }}</a>
        } @else {
          <button class="btn btn-secondary" type="button" (click)="auth.login()" i18n>
            Sign in to tip {{ offer.price }}
          </button>
        }
        <p class="mt-2 text-sm text-fg-3" i18n>Test marketplace. No real payments.</p>
        <p class="mt-2 text-sm text-fg-3" i18n>Optional. A tip doesn’t unlock content.</p>
      </div>
    }
    @if (host(); as host) {
      <p class="mt-5 text-sm" data-testid="support-link">
        <a
          class="link break-words"
          target="_blank"
          rel="ugc nofollow noopener noreferrer"
          [href]="url()"
          i18n
          >Support the creator on {{ host }}</a
        >&ngsp;<span class="text-fg-3" i18n>(another site, in a new tab)</span>
      </p>
    }
  `,
})
export class SupportLinkComponent {
  protected readonly auth = inject(AuthService);
  private readonly workspaces = inject(WorkspaceService);
  readonly tip = input<Purchase | null>();
  protected readonly offer = computed(() => {
    const tip = this.tip();
    const offer = tip?.offers.find(({ kind }) => kind === 'tip');
    const url = tip?.url && this.workspaces.accountLink(tip.url);
    return offer && url ? { url, price: priceOf(offer) } : null;
  });
  readonly url = input<string | null>();
  protected readonly host = computed(() => {
    const url = this.url() ?? '';
    return URL.canParse(url) && url.startsWith('https://') ? new URL(url).host : '';
  });
}
