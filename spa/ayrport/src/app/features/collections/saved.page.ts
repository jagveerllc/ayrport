import { Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Instance } from '@/core/instance';
import { WorkCard } from '../works/work-card';
import { Library } from '../works/works';
import { CollectionCardComponent } from './collection-card';
import { SavedCollections } from './collections';

/** What the person saved: collections and titles. Before they sign in it is what this browser keeps. */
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
      @if (lists) {
        <h2 class="section-title mb-4.5" i18n>Collections</h2>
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
      <h2 class="section-title mt-13 mb-4.5" i18n>Titles</h2>
      @if (library.saved().length) {
        <div class="tiles">
          @for (card of library.saved(); track card.id) {
            <app-work-card [card]="card" [mixed]="true" />
          }
        </div>
      } @else if (!library.loading()) {
        <a class="btn btn-secondary" routerLink="/works" i18n>Discover works to save</a>
      }
      @if (library.loading() || collections.loading()) {
        <p class="text-fg-2" role="status" i18n>Loading…</p>
      }
    </section>
  `,
})
export class SavedPage {
  protected readonly library = inject(Library);
  protected readonly collections = inject(SavedCollections);
  protected readonly lists = inject(Instance).listsWorks;
  /** How much this browser kept from before they signed in. */
  protected readonly guest = computed(
    () => this.library.guest().length + this.collections.guest().length
  );
  protected readonly errors = computed(() =>
    [this.library.error(), this.collections.error()].filter(Boolean)
  );

  protected async import(): Promise<void> {
    await this.library.import();
    await this.collections.import();
  }
}
