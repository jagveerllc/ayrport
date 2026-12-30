import { HttpClient } from '@angular/common/http';
import {
  Component,
  DOCUMENT,
  Injectable,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { formatMoney } from '@jagveerllc/platform/i18n';
import { type Subscription, fromEvent } from 'rxjs';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { studioKind, type StudioGame } from './studio-game';

/** Accounts' answer about the sale, or the tips, of a title. */
export interface Offer {
  /** What a price here has to follow. */
  policy: {
    basisPoints: number;
    minimumCents: number;
    maximumCents: number;
    payoutCents: number;
    holdDays: number;
  };
  state: 'new' | 'pending' | 'active' | 'paused' | 'rejected' | 'suspended';
  /** The version that the state is about: a new one, while that is reviewed. */
  version: string;
  /** The version that a review last approved. People may have bought it. */
  approved?: string | null;
  reason?: string | null;
  /** What it still needs before it can be sold. */
  sampleIssue?: string | null;
  /** What the seller still has to do in Accounts. */
  seller?: 'apply' | 'review' | 'attention' | 'payouts' | 'ready' | null;
  /** Another owner of the workspace sells it: they alone set its price. */
  shared?: boolean;
}

export const dollars = (cents: number): string => formatMoney(cents, 'usd');

/** Cents of what somebody typed, or null when it isn't a price that this policy allows. */
export function priceCents(
  text: string,
  policy: Pick<Offer['policy'], 'minimumCents' | 'maximumCents'> = {
    minimumCents: 1,
    maximumCents: 999_999,
  }
): number | null {
  const match = /^(\d{0,4})(?:[.,](\d{1,2}))?$/.exec(text.trim());
  if (!match) return null;
  const cents = Number(match[1]) * 100 + Number((match[2] ?? '').padEnd(2, '0'));
  return cents >= policy.minimumCents && cents <= policy.maximumCents ? cents : null;
}

/** The text of the price box for a title. */
export const priceText = (cents = 0): string => (cents ? (cents / 100).toFixed(2) : '');

/** What a page of the Studio knows about the sale of its title. Only an owner of the workspace asks. */
@Injectable()
export class StudioSale {
  private readonly http = inject(HttpClient);
  private readonly workspaces = inject(WorkspaceService);
  readonly offer = signal<Offer | null>(null);
  readonly busy = signal(false);
  readonly error = signal('');
  /** The seller's page in Accounts. */
  readonly sellerPage = computed(() => {
    const account = this.workspaces.accountUrl('account');
    return account && this.workspaces.accountLink(new URL('/marketplace?view=sell', account).href);
  });
  /** Why this person can't sell yet, and whether that keeps a paid title from being published. */
  readonly step = computed(() => {
    switch (this.offer()?.seller) {
      case 'apply':
        return {
          text: 'To get paid you first apply as a seller. It takes a few minutes, and each application is reviewed.',
          link: 'Apply as a seller',
          blocks: 'Apply as a seller before you publish it with a price.',
        };
      case 'review':
        return {
          text: 'Your seller application is in review. You get an email once it is decided.',
          link: 'See your application',
          blocks: 'You can publish it with a price once your seller application is approved.',
        };
      case 'attention':
        return {
          text: 'Your seller settings need your attention.',
          link: 'Open your seller settings',
          blocks: 'Check your seller settings before you publish it with a price.',
        };
      case 'payouts':
        return {
          text: 'Your payouts aren’t set up yet: Stripe still needs some details from you. Nobody can pay you before that.',
          link: 'Finish your payout setup',
          blocks: '',
        };
      default:
        return null;
    }
  });
  private title = '';
  private request?: Subscription;
  private readonly untilDestroyed = takeUntilDestroyed<Offer>();

  constructor() {
    // Somebody who comes back from Accounts may have done what was missing.
    fromEvent(inject(DOCUMENT).defaultView!, 'focus')
      .pipe(takeUntilDestroyed())
      .subscribe(() => {
        if (this.step() && !this.busy()) this.ask();
      });
  }

  load(title: string): void {
    this.title = title;
    this.ask();
  }

  /** Offers the title, or another version of it for the review that it needs, or stops its sale. */
  send(action: 'offer' | 'pause', release?: string): void {
    if (!this.busy()) this.ask({ action, ...(release && { release }) });
  }

  private ask(body?: object): void {
    const path = `/api/games/${encodeURIComponent(this.title)}/listing`;
    this.request?.unsubscribe();
    this.busy.set(true);
    this.error.set('');
    this.request = (
      body
        ? this.http.post<Offer>(path, body, inlineErrors())
        : this.http.get<Offer>(path, inlineErrors())
    )
      .pipe(this.untilDestroyed)
      .subscribe({
        next: (offer) => {
          this.offer.set(offer);
          this.busy.set(false);
        },
        error: (error) => {
          this.error.set(errorMessage(error));
          this.busy.set(false);
        },
      });
  }
}

/** Where the sale, or the tips, of a published title stand, with the one thing to do about it. */
@Component({
  selector: 'app-studio-sale',
  template: `
    @if (view(); as sale) {
      <h2 class="section-title" id="sale-title">{{ sale.title }}</h2>
      <p class="text-sm text-fg-2">{{ sale.text }}</p>
      @if (sale.reason) {
        <p class="box p-3 text-sm">{{ sale.reason }}</p>
      }
      @if (store.step(); as step) {
        <p class="box p-3 text-sm">
          <span
            >{{ step.text }}
            @if (store.sellerPage(); as url) {
              <a class="link" [href]="url" target="_blank" rel="noopener">{{ step.link }}</a>
            }
          </span>
        </p>
      }
      @if (store.offer()?.shared) {
        <p class="text-sm text-fg-2">
          Another owner of this workspace sells it and gets its earnings.
        </p>
      }
      @if (sale.label) {
        <button
          type="button"
          class="btn"
          [class]="sale.action === 'pause' ? 'btn-secondary' : 'btn-primary'"
          [disabled]="store.busy() || !!sale.waits"
          (click)="act(sale.action)"
        >
          {{ store.busy() ? 'Working…' : sale.label }}
        </button>
      }
    } @else {
      <h2 class="section-title" id="sale-title">Sale</h2>
      <p class="text-sm text-fg-2" role="status">{{ store.busy() ? 'Checking…' : '' }}</p>
    }
    @if (store.error()) {
      <p class="text-sm text-danger-fg" role="alert">{{ store.error() }}</p>
      <button
        type="button"
        class="btn btn-secondary"
        [disabled]="store.busy()"
        (click)="store.load(item().id)"
      >
        Check again
      </button>
    }
  `,
  host: {
    class: 'card grid content-start justify-items-start gap-3 wrap-anywhere',
    role: 'region',
    'aria-labelledby': 'sale-title',
  },
})
export class StudioSaleComponent {
  protected readonly store = inject(StudioSale);
  readonly item =
    input.required<Pick<StudioGame, 'id' | 'kind' | 'paid' | 'price' | 'activeReleaseId'>>();
  /** The version to publish: its review is done. */
  readonly activate = output<string>();

  protected readonly view = computed(() => {
    const offer = this.store.offer();
    if (!offer) return null;
    const { paid, price = 0, kind, activeReleaseId } = this.item();
    const name = studioKind(kind);
    const amount = dollars(price);
    const newer = !!paid && offer.version !== activeReleaseId;
    const base = { reason: '', waits: '', action: 'offer' as 'offer' | 'pause' | 'activate' };
    switch (offer.state) {
      case 'active':
        if (newer)
          return {
            ...base,
            title: 'Your new version is approved',
            text: 'Publish it to sell it. People who bought the last one get it too.',
            action: 'activate' as const,
            label: 'Publish the new version',
          };
        if (this.store.step())
          return {
            ...base,
            title: paid ? 'Approved, but not on sale yet' : 'Approved, but tips are not on yet',
            text: paid
              ? `Nobody can buy it yet. The sale for ${amount} starts by itself once this is done:`
              : `Nobody can leave a tip yet. Tips of ${amount} start by themselves once this is done:`,
            label: '',
          };
        return {
          ...base,
          title: paid ? `On sale for ${amount}` : `Tips of ${amount} are on`,
          text: paid
            ? 'When you stop, people who bought it keep it.'
            : `The ${name} stays free for everyone.`,
          action: 'pause' as const,
          label: paid ? 'Stop selling' : 'Turn tips off',
        };
      case 'pending':
        return {
          ...base,
          title: 'In review',
          text: newer
            ? 'Your new version is being checked. People who bought it keep the last one, and nobody else can buy it until then.'
            : paid
              ? `Each title is checked before it is sold. The sale starts by itself once it is approved, and you get an email. Until then nobody can open the full ${name}.`
              : 'Each title is checked before people can leave a tip. Tips start by themselves once it is approved, and you get an email.',
          label: '',
        };
      case 'suspended':
        return {
          ...base,
          title: 'This sale was stopped',
          text: 'Contact the people who run this Ayrport before you offer it again.',
          reason: offer.reason ?? '',
          label: '',
        };
      case 'rejected':
        return {
          ...base,
          title: 'It needs a change',
          text: 'Change this, then send it for review again.',
          reason: offer.reason ?? offer.sampleIssue ?? '',
          waits: offer.sampleIssue ?? '',
          label: 'Send it for review',
        };
      default:
        return {
          ...base,
          title: paid ? 'Not on sale' : 'Tips are off',
          text: paid
            ? 'Nobody can buy it right now. People who bought it keep it.'
            : `The ${name} is free, and its page asks for no tip.`,
          reason: offer.sampleIssue ?? '',
          waits: offer.sampleIssue ?? '',
          label: paid ? 'Put it on sale' : 'Turn tips on',
        };
    }
  });

  protected act(action: 'offer' | 'pause' | 'activate'): void {
    if (action === 'activate') this.activate.emit(this.store.offer()!.version);
    else this.store.send(action);
  }
}
