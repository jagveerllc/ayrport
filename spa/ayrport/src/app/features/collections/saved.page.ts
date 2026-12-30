import { httpResource } from '@angular/common/http';
import { Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { inlineErrors } from '@jagveerllc/platform/http';
import { Instance } from '@/core/instance';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { WorkCard } from '../works/work-card';
import { type Card, Library } from '../works/works';
import { CollectionCardComponent } from './collection-card';
import { SavedCollections } from './collections';

/**
 * What the person bought, which is there without saving it, and what they saved: collections and titles. Before they sign in
 * it is what this browser keeps.
 */
@Component({
  imports: [CollectionCardComponent, RouterLink, WorkCard],
  template: `
    <section class="page">
      <header class="mast">
        <h1 class="heavy giant" i18n>Saved</h1>
      </header>
      @if (!library.auth.userId()) {
        <p class="mb-8 text-fg-3" i18n>
          This stays in this browser. Sign in to have it everywhere.
        </p>
      } @else if (guest()) {
        <button
          type="button"
          class="btn btn-secondary mb-8"
          [disabled]="library.busy() || collections.busy()"
          (click)="import()"
          i18n
        >
          Import saves from this browser ({{ guest() }})
        </button>
      }
      @for (error of errors(); track error) {
        <p class="mb-5 font-semibold" role="alert">{{ error }}</p>
      }
      @if (purchased().length) {
        <section class="mb-13" aria-labelledby="purchased">
          <div class="mb-4.5 flex flex-wrap items-baseline justify-between gap-x-6 gap-y-1">
            <h2 id="purchased" class="section-title" i18n>Purchased</h2>
            @if (receipts(); as href) {
              <a class="link" [href]="href" i18n>Receipts and refunds</a>
            }
          </div>
          <div class="tiles">
            @for (card of purchased(); track card.id) {
              <app-work-card [card]="card" [mixed]="true" />
            }
          </div>
        </section>
      }
      @if (lists) {
        <h2 class="section-title mb-4.5" i18n>Saved collections</h2>
        @if (collections.saved().length) {
          <div class="collection-tiles">
            @for (card of collections.saved(); track card.id) {
              <app-collection-card [card]="card" [style.--at]="$index % 24" />
            }
          </div>
        } @else if (!collections.loading()) {
          <a class="btn btn-secondary" routerLink="/collections" i18n>Explore collections</a>
        }
      }
      <h2 class="section-title mb-4.5" [class.mt-13]="lists" i18n>Saved titles</h2>
      @if (library.saved().length) {
        <div class="tiles">
          @for (card of library.saved(); track card.id) {
            <app-work-card [card]="card" [mixed]="true" />
          }
        </div>
      } @else if (!library.loading()) {
        <a class="btn btn-secondary" routerLink="/artifacts" i18n>Discover artifacts to save</a>
      }
      @if (library.loading() || collections.loading() || purchases.isLoading()) {
        <p class="text-fg-2" role="status" i18n>Loading…</p>
      }
    </section>
  `,
})
export class SavedPage {
  protected readonly library = inject(Library);
  protected readonly collections = inject(SavedCollections);
  protected readonly lists = inject(Instance).lists('game');
  private readonly workspaces = inject(WorkspaceService);
  protected readonly purchases = httpResource<Card[]>(() =>
    this.library.auth.userId() ? { url: '/api/purchases', ...inlineErrors() } : undefined
  );
  protected readonly purchased = computed(() =>
    this.purchases.hasValue() ? this.purchases.value() : []
  );
  /** The person's purchases in Accounts. It takes a `product` for what they want to buy, and `app` for where they come from. */
  protected readonly receipts = computed(() => {
    const account = this.workspaces.accountUrl('account');
    if (!account) return null;
    const url = new URL('/marketplace', account);
    for (const [key, value] of new URL(account).searchParams)
      url.searchParams.set(key === 'product' ? 'app' : key, value);
    return url.href;
  });
  /** How much this browser kept from before they signed in. */
  protected readonly guest = computed(
    () => this.library.guest().length + this.collections.guest().length
  );
  protected readonly errors = computed(() =>
    [
      this.purchases.error() && $localize`Purchased titles could not be loaded.`,
      this.library.error(),
      this.collections.error(),
    ].filter(Boolean)
  );

  protected async import(): Promise<void> {
    await this.library.import();
    await this.collections.import();
  }
}
