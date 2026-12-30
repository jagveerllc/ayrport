import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { formatMoney } from '@jagveerllc/platform/i18n';
import { formatCount } from './play-stats';
import { StudioSale } from './studio-sale';

/** Paid sales or tips. The amounts are cents: `net` before tax, and `share` what the creator gets of it. */
interface SalesTotal {
  count: number;
  returned: number;
  net: number;
  share: number;
}

/** `GET /api/games/{id}/listing/sales`: what the person who sells a title sold of it. */
export interface TitleSales {
  kind: 'sale' | 'tip';
  currency: string;
  period: SalesTotal;
  allTime: SalesTotal;
}

/** What a title sold, in its statistics and for the same days. Accounts has every single sale and the payouts. */
@Component({
  selector: 'app-studio-sales',
  template: `
    @if (error()) {
      <h3 class="text-sm font-medium text-fg">Sales</h3>
      <p class="mt-2 text-sm text-danger-fg" role="alert">{{ error() }}</p>
    } @else if (shown()) {
      @for (sale of sales(); track sale.kind + sale.currency) {
        <h3 class="text-sm font-medium text-fg not-first:mt-5">{{ title(sale) }}</h3>
        <dl class="mt-2 grid grid-cols-2 gap-4 sm:grid-cols-4" [attr.data-testid]="sale.kind">
          <div>
            <dt class="text-xs text-fg-3">{{ sale.kind === 'sale' ? 'Sold' : 'Received' }}</dt>
            <dd class="mt-1 text-2xl font-semibold text-fg">{{ count(sale.period.count) }}</dd>
            @if (sale.period.returned; as returned) {
              <dd class="text-xs text-fg-3">{{ count(returned) }} refunded</dd>
            }
          </div>
          <div>
            <dt class="text-xs text-fg-3">You earned</dt>
            <dd class="mt-1 text-2xl font-semibold text-fg">
              {{ money(sale.period.share, sale.currency) }}
            </dd>
            @if (sale.period.net) {
              <dd class="text-xs text-fg-3">
                of {{ money(sale.period.net, sale.currency) }} before tax
              </dd>
            }
          </div>
          <div>
            <dt class="text-xs text-fg-3">
              {{ sale.kind === 'sale' ? 'Sold' : 'Received' }} altogether
            </dt>
            <dd class="mt-1 text-2xl font-semibold text-fg">{{ count(sale.allTime.count) }}</dd>
          </div>
          <div>
            <dt class="text-xs text-fg-3">Earned altogether</dt>
            <dd class="mt-1 text-2xl font-semibold text-fg">
              {{ money(sale.allTime.share, sale.currency) }}
            </dd>
          </div>
        </dl>
      } @empty {
        <h3 class="text-sm font-medium text-fg">{{ paid() ? 'Sales' : 'Tips' }}</h3>
        <p class="mt-2 text-sm text-fg-2">
          @if (store.offer()?.shared) {
            Another owner of this workspace sells it and sees its sales.
          } @else {
            {{ paid() ? 'Nobody has bought it yet.' : 'Nobody has left a tip yet.' }}
          }
        </p>
      }
      @if (sales()?.length) {
        <p class="mt-2 text-xs text-fg-3">
          What you earned is after our fee, the payment costs and refunds.
          @if (store.sellerPage(); as page) {
            <a class="link" [href]="page">See each sale and your payouts</a>
          }
        </p>
      }
    }
  `,
  host: { '[class]': "shown() || error() ? 'mt-5 block border-t border-line pt-4' : 'hidden'" },
})
export class StudioSalesComponent {
  private readonly http = inject(HttpClient);
  protected readonly store = inject(StudioSale);

  readonly gameId = input.required<string>();
  readonly days = input.required<number>();
  readonly paid = input(false);
  /** What it costs, or the tip that it asks for. */
  readonly price = input(0);

  protected readonly sales = signal<TitleSales[] | null>(null);
  protected readonly error = signal('');
  /** A free title without tips has nothing to say, unless it was sold before. */
  protected readonly shown = computed(
    () => !!this.sales() && (!!this.sales()!.length || this.price() > 0)
  );
  protected readonly count = formatCount;
  protected readonly money = formatMoney;

  constructor() {
    effect((onCleanup) => {
      this.error.set('');
      const request = this.http
        .get<{ sales: TitleSales[] }>(
          `/api/games/${encodeURIComponent(this.gameId())}/listing/sales`,
          { ...inlineErrors(), params: { days: this.days() } }
        )
        .subscribe({
          next: ({ sales }) => this.sales.set(sales),
          error: () => this.error.set('The sales could not be loaded.'),
        });
      onCleanup(() => request.unsubscribe());
    });
  }

  protected title({ kind }: TitleSales): string {
    return kind === 'sale' ? 'Sales' : 'Tips';
  }
}
