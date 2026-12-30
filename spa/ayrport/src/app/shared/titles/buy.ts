import { Component, DOCUMENT, computed, inject, input } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { RegionDatePipe, formatMoney } from '@jagveerllc/platform/i18n';
import { WorkspaceService } from '@/core/workspaces/workspace.service';

/** Access to a title through a one-time license or subscription. */
export interface Offer {
  label: string;
  kind: string;
  /** Before tax, in the currency's smallest unit. */
  amount: number;
  currency: string;
}

/** What a title costs that this person hasn't bought, and where to buy it. Without offers Accounts didn't name a price. */
export interface Purchase {
  url: string;
  offers: Offer[];
}

/** "$5.00", "$2.00 per month" */
export function priceOf({ kind, amount, currency }: Offer): string {
  const price = formatMoney(amount, currency);
  if (kind === 'monthly') return $localize`${price}:price: per month`;
  return kind === 'yearly' ? $localize`${price}:price: per year` : price;
}

/** What a list says about a title that has to be bought: its first price. Empty for every other title. */
export function priceLine(purchase: Purchase | null | undefined): string {
  if (!purchase) return '';
  if (!purchase.url && !purchase.offers.length) return $localize`Not on sale`;
  const [first] = purchase.offers;
  return first ? priceOf(first) : $localize`For sale`;
}

/**
 * The prices of a title and the button to buy it, in place of the one that opens it:
 * `<div class="title-actions"><app-buy [purchase]="card.purchase" />…</div>`. The payment is made in the account center.
 */
@Component({
  selector: 'app-buy',
  imports: [RegionDatePipe],
  // Someone who comes back from the account center with the browser's own button may have bought it.
  host: { class: 'contents', '(window:pageshow)': 'returned($event)' },
  template: `
    @let offers = purchase().offers;
    @if (offers.length) {
      <ul class="title-prices" data-testid="prices">
        @for (offer of offers; track $index) {
          <li>
            @if (offers.length > 1) {
              <span>{{ offer.label }}</span>&ngsp;
            }
            <strong>{{ priceOf(offer) }}</strong>&ngsp;<span i18n>before tax</span>
          </li>
        }
      </ul>
    }
    @if (own()) {
      @if (offers.length) {
        <p class="basis-full font-semibold" i18n>You sell this title. This is what buyers see.</p>
      } @else {
        <p class="basis-full font-semibold" i18n>
          You sell this title, but nobody can buy it right now. Its page in Studio says why.
        </p>
      }
    } @else if (personal()) {
      <p class="basis-full text-sm font-semibold" i18n>
        One payment for a personal, nontransferable license to access this title here.
      </p>
    }
    @if (own()) {
      <a class="title-go title-play" data-testid="seller-settings" [href]="link()" i18n
        >Open seller settings</a
      >
    } @else if (until(); as day) {
      <p class="basis-full font-semibold" i18n>
        It can’t be opened until
        {{ day | regionDate: { month: 'long', day: 'numeric', timeZone: 'UTC' } }}, so it isn’t sold
        before then.
      </p>
    } @else if (!link()) {
      <p class="basis-full font-semibold" i18n>Not on sale right now</p>
    } @else if (auth.isAuthenticated()) {
      <a class="title-go title-play" data-testid="buy" [href]="link()">
        @if (offers.length) {
          <ng-container i18n>Buy</ng-container>
        } @else {
          <ng-container i18n>View purchase options</ng-container>
        }
      </a>
    } @else {
      <button
        type="button"
        class="title-go title-play"
        data-testid="buy"
        (click)="auth.login()"
        i18n
      >
        Sign in to buy
      </button>
    }
  `,
})
export class Buy {
  protected readonly auth = inject(AuthService);
  private readonly workspaces = inject(WorkspaceService);
  private readonly document = inject(DOCUMENT);
  readonly purchase = input.required<Purchase>();
  /** When it can be opened again, while its publisher has no downloads left this month. */
  readonly until = input<string | null>();
  protected readonly priceOf = priceOf;
  protected readonly link = computed(() => this.workspaces.accountLink(this.purchase().url));

  private readonly query = computed(() => {
    const url = this.link();
    return url ? new URL(url).searchParams : null;
  });
  protected readonly own = computed(() => this.query()?.get('view') === 'sell');
  protected readonly personal = computed(() => this.query()?.get('offer')?.startsWith('listing-'));

  protected returned(event: PageTransitionEvent): void {
    if (event.persisted) this.document.defaultView?.location.reload();
  }
}
