import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { formatMoney } from '@jagveerllc/platform/i18n';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import type { StudioGame } from './studio-game';

type Title = Pick<
  StudioGame,
  'id' | 'title' | 'kind' | 'isPublished' | 'saleBound' | 'audience' | 'activeReleaseId'
>;
type Kind = 'sale' | 'tip';
type Action = 'submit' | 'price' | 'publish' | 'pause' | 'resume';
interface Policy {
  revision: number;
  basisPoints: number;
  minimumCents: number;
  maximumCents: number;
  payoutCents: number;
  holdDays: number;
  refundDays: number;
}
interface Listing {
  policy: Policy;
  kind: Kind;
  state: 'new' | 'pending' | 'approved' | 'rejected' | 'paused' | 'active' | 'suspended';
  amount: number;
  fee: number;
  revision: number;
  version: string;
  label: string;
  reason?: string | null;
  sampleIssue?: string | null;
  saleBound: boolean;
  /** Another owner of the workspace sells it: they alone set its price and publish its offer. */
  shared?: boolean;
}

const samples: Record<Title['kind'], string> = {
  game: 'Gamelets are always free. Put each gamelet and its assets in its own gamelets/<slug>/ folder with an index.html.',
  story:
    'Story samples stay free. Prepare an excerpt with its own index.html and assets in excerpts/<slug>/.',
  poem: 'The whole poem needs a license. Include a shorter excerpt to let people discover it in Explore.',
  image:
    'The first graphic stays free. Include at least two graphics and select the first as the cover.',
  track: 'Listeners get a free sample. Include a clip shorter than the full recording.',
};

/** Keep currency in cents. Reject fractional cents, pasted exponents and out-of-range prices. */
export function priceCents(
  text: string,
  policy: Pick<Policy, 'minimumCents' | 'maximumCents'>
): number | null {
  const match = /^(\d{0,4})(?:[.,](\d{1,2}))?$/.exec(text.trim());
  if (!match) return null;
  const cents = Number(match[1]) * 100 + Number((match[2] ?? '').padEnd(2, '0'));
  return cents >= policy.minimumCents && cents <= policy.maximumCents ? cents : null;
}

@Component({
  selector: 'app-studio-selling',
  templateUrl: './studio-selling.html',
  host: { class: 'card block max-w-2xl space-y-4 wrap-anywhere' },
})
export class StudioSelling {
  private readonly http = inject(HttpClient);
  private readonly workspaces = inject(WorkspaceService);
  readonly item = input.required<Title>();
  readonly releases = input<readonly { id: string; version?: string | null }[]>([]);
  readonly bound = output<void>();
  protected readonly candidate = signal('');
  protected readonly alternatives = computed(() =>
    this.releases().filter((release) => release.id !== this.item().activeReleaseId)
  );
  protected readonly replacement = computed(() => {
    const selection = this.candidate();
    return this.sale() &&
      this.item().saleBound &&
      this.alternatives().some((r) => r.id === selection)
      ? selection
      : '';
  });
  protected readonly seller = computed(() => {
    const account = this.workspaces.accountUrl('account');
    return account && this.workspaces.accountLink(new URL('/marketplace?view=sell', account).href);
  });
  protected readonly kind = signal<Kind>('sale');
  protected readonly sale = computed(() => this.kind() === 'sale');
  protected readonly sample = computed(() => samples[this.item().kind]);
  protected readonly listing = signal<Listing | null>(null);
  protected readonly price = signal('');
  protected readonly amount = computed(() => {
    const policy = this.listing()?.policy;
    return policy ? priceCents(this.price(), policy) : null;
  });
  protected readonly fee = computed(() =>
    Math.round(((this.amount() ?? 0) * (this.listing()?.policy.basisPoints ?? 0)) / 10000)
  );
  protected readonly money = (amount: number) => formatMoney(amount, 'usd');
  protected readonly loading = signal(false);
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly refresh = signal(0);
  protected readonly endpoint = computed(
    () => '/api/games/' + encodeURIComponent(this.item().id) + '/listing'
  );
  private readonly version = computed(() => this.replacement() || this.item().activeReleaseId);
  protected readonly eligible = computed(() => this.version() && this.item().audience === 'Public');
  protected readonly submit = computed(() => {
    const offer = this.listing();
    return (
      offer &&
      offer.state !== 'suspended' &&
      (offer.state === 'new' ||
        offer.state === 'rejected' ||
        offer.version !== this.version() ||
        offer.label !== this.item().title)
    );
  });
  protected readonly editable = computed(() => {
    const offer = this.listing();
    return (
      offer &&
      (this.submit() ||
        (!offer.shared &&
          !this.replacement() &&
          ['approved', 'active', 'paused'].includes(offer.state)))
    );
  });
  protected readonly changed = computed(() => this.amount() !== this.listing()?.amount);
  protected readonly status: Record<Listing['state'], string> = {
    new: 'Not listed',
    pending: 'In review',
    approved: 'Approved',
    rejected: 'Changes requested',
    paused: 'Paused',
    active: 'Live',
    suspended: 'Suspended',
  };
  private readonly untilDestroyed = takeUntilDestroyed<Listing>();

  constructor() {
    effect((cleanup) => {
      this.refresh();
      const kind = this.kind();
      const replacement = this.replacement();
      const item = this.item();
      this.error.set('');
      this.notice.set('');
      this.listing.set(null);
      this.loading.set(false);
      if (!item.activeReleaseId && !replacement) return;
      this.loading.set(true);
      const request = this.http
        .post<Listing>(
          this.endpoint() + '/status',
          { kind, ...(replacement && { replacement }) },
          inlineErrors()
        )
        .subscribe({
          next: (offer) => {
            this.loading.set(false);
            this.show(offer);
          },
          error: (error) => {
            this.loading.set(false);
            this.error.set(errorMessage(error));
          },
        });
      cleanup(() => request.unsubscribe());
    });
  }

  private show(offer: Listing): void {
    this.listing.set(offer);
    this.price.set(offer.amount ? (offer.amount / 100).toFixed(2) : '');
    if (offer.saleBound && !this.item().saleBound) this.bound.emit();
  }

  protected save(action: Action): void {
    const item = this.item(),
      offer = this.listing(),
      kind = this.kind();
    const version = item.activeReleaseId;
    const replacement = this.replacement();
    if (!version && !(replacement && action === 'submit')) return;
    if (!offer || offer.kind !== kind || this.saving() || this.loading()) return;
    const priced = action === 'submit' || action === 'price';
    if (
      action !== 'pause' &&
      (!this.eligible() ||
        offer.sampleIssue ||
        (priced
          ? !this.editable() || !this.amount()
          : offer.shared || this.changed() || this.submit() || !item.isPublished))
    )
      return;
    const body = {
      kind,
      action,
      revision: offer.revision,
      ...(action !== 'pause' && { policyRevision: offer.policy.revision }),
      version,
      ...(action === 'submit' && replacement && { replacement }),
      ...(priced && { amount: this.amount() }),
    };
    this.saving.set(true);
    this.error.set('');
    this.notice.set('');
    // Any intervening release change must be read back, including after an uncertain write.
    this.http
      .post<Listing>(this.endpoint(), body, inlineErrors())
      .pipe(this.untilDestroyed)
      .subscribe({
        next: (updated) => {
          this.saving.set(false);
          if (this.item() !== item) {
            this.refresh.update((n) => n + 1);
            return;
          }
          this.show(updated);
          this.notice.set(action === 'submit' ? 'Sent for review.' : 'Offer updated.');
        },
        error: (error) => {
          this.saving.set(false);
          this.listing.set(null);
          this.error.set(errorMessage(error) + ' Refresh the offer before trying again.');
        },
      });
  }
}
