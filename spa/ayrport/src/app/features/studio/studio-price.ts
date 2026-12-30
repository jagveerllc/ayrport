import { Component, computed, inject, input, model } from '@angular/core';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { type Audience, audienceText, studioKind, type StudioGame } from './studio-game';
import { StudioSale, dollars, priceCents } from './studio-sale';
import { StudioSellerStepsComponent } from './studio-seller-steps';

/** What stays free of a paid title, and what that needs. */
const FREE_PART: Record<StudioGame['kind'], string> = {
  game: 'The page and its gamelets stay free. Each gamelet needs its own folder with an index.html and all its files.',
  story:
    'An excerpt stays free, so a story with a price needs one, in its own folder with an index.html.',
  poem: 'The excerpt stays free. Leave it empty to keep the whole poem for buyers.',
  image: 'The first graphic stays free as the cover, so add at least two.',
  track: 'A short clip stays free. Cut it when you upload the recording.',
};

/** What a title costs and who can open it once this is saved. */
export function accessText(
  { kind }: Pick<StudioGame, 'kind'>,
  paid: boolean,
  price: string,
  audience: Audience
): string {
  if (!paid) return `Free. ${audienceText(audience, kind)}`;
  const cents = priceCents(price);
  return `${cents ? dollars(cents) + '. ' : ''}Only people who buy it can open the full ${studioKind(kind)}.`;
}

/** Whether a title is free or paid, and what it costs. */
@Component({
  selector: 'app-studio-price',
  imports: [StudioSellerStepsComponent],
  template: `
    @if (editable()) {
      <fieldset class="grid min-w-0 gap-3" [disabled]="disabled()">
        <legend class="text-sm font-medium text-fg">Price</legend>
        <div class="mt-2 grid grid-cols-2 gap-2">
          @for (choice of choices; track choice.name) {
            <label class="box flex cursor-pointer items-center gap-3 p-3 font-medium">
              <input
                type="radio"
                class="checkbox"
                name="price-kind"
                [checked]="paid() === choice.paid"
                (change)="choose(choice.paid)"
              />
              {{ choice.name }}
            </label>
          }
        </div>
        <label class="block text-sm font-medium text-fg">
          {{ paid() ? 'Price in US dollars' : 'Tip in US dollars (optional)' }}
          <input
            #amount
            class="input mt-2"
            type="text"
            inputmode="decimal"
            autocomplete="off"
            data-testid="price"
            [placeholder]="paid() ? '3.00' : 'No tips'"
            [value]="text()"
            (input)="text.set(amount.value)"
            [attr.aria-invalid]="wrong() ? true : null"
            aria-describedby="price-help"
          />
        </label>
        <p id="price-help" class="text-sm" [class]="wrong() ? 'text-danger-fg' : 'text-fg-2'">
          @if (wrong()) {
            Enter an amount from {{ money(limits().minimumCents) }} to
            {{ money(limits().maximumCents) }}, such as 3.00.
          } @else if (cents() && sale.offer()) {
            You get {{ money(cents()! - fee()) }} {{ paid() ? 'of each sale' : 'of each tip' }},
            after the {{ limits().basisPoints / 100 }}% fee and before card fees.
          } @else if (paid()) {
            People pay once and keep it.
          } @else {
            The {{ name() }} is free. With an amount here, its page also asks for a tip.
          }
        </p>
        @if (paid()) {
          <p class="text-sm" [class]="missing() ? 'box p-3' : 'text-fg-2'">
            {{ missing() || freePart() }}
          </p>
        }
        <!-- Once it is live with a price, the card of its sale has them. -->
        @if ((paid() || text().trim()) && !(item().isPublished && item().price)) {
          <app-studio-seller-steps [missing]="sale.missing()" [page]="sale.sellerPage()" />
        }
      </fieldset>
    } @else if (item().paid || item().price) {
      <p class="text-sm" data-testid="price-set">
        <span class="font-medium text-fg">{{
          item().paid
            ? 'Paid, ' + money(item().price!)
            : 'Free, with a tip of ' + money(item().price!)
        }}</span>
        <span class="block text-fg-2">{{
          sale.offer()?.shared
            ? 'Another owner of this workspace sells it. Only they can change its price.'
            : item().creatorSales
              ? 'Only an owner of the workspace can change this.'
              : 'Selling is turned off here, so this can’t change right now.'
        }}</span>
      </p>
    }
  `,
})
export class StudioPriceComponent {
  private readonly workspaces = inject(WorkspaceService);
  protected readonly sale = inject(StudioSale);
  readonly item =
    input.required<Pick<StudioGame, 'kind' | 'paid' | 'price' | 'creatorSales' | 'isPublished'>>();
  readonly disabled = input(false);
  /** What the sale of it still misses, when the page can tell. */
  readonly missing = input('');
  readonly paid = model.required<boolean>();
  /** What is in the price box. */
  readonly text = model.required<string>();

  protected readonly choices = [
    { name: 'Free', paid: false },
    { name: 'Paid', paid: true },
  ];
  protected readonly money = dollars;
  protected readonly editable = computed(
    () => !!this.item().creatorSales && this.workspaces.isOwner() && !this.sale.offer()?.shared
  );
  protected readonly name = computed(() => studioKind(this.item().kind));
  protected readonly freePart = computed(() => FREE_PART[this.item().kind]);
  protected readonly limits = computed(
    () => this.sale.offer()?.policy ?? { basisPoints: 0, minimumCents: 1, maximumCents: 999_999 }
  );
  protected readonly cents = computed(() => priceCents(this.text(), this.limits()));
  protected readonly wrong = computed(() => !!this.text().trim() && this.cents() === null);
  protected readonly fee = computed(() =>
    Math.round(((this.cents() ?? 0) * this.limits().basisPoints) / 10_000)
  );

  /** A price and a tip are different things: neither turns into the other. */
  protected choose(paid: boolean): void {
    if (paid === this.paid()) return;
    this.paid.set(paid);
    this.text.set('');
  }
}

/** Why a price can't be saved, or nothing. */
export const priceIssue = (paid: boolean, text: string, sale: StudioSale): string =>
  !text.trim()
    ? paid
      ? 'Enter a price.'
      : ''
    : priceCents(text, sale.offer()?.policy) === null
      ? paid
        ? 'Check the price.'
        : 'Check the tip.'
      : '';
