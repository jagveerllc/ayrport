import { HttpClient } from '@angular/common/http';
import { Component, effect, inject, input, untracked } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { LoadMore, type Page, pagedList } from '@jagveerllc/platform/lists';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';
import { CollectionCardComponent } from '../collections/collection-card';
import type { CollectionCard } from '../collections/collections';
import { WorkCard } from '../works/work-card';
import type { Card } from '../works/works';

/** What everyone can open of one person or Team: their titles, newest first, and their collections. */
@Component({
  selector: 'app-maker-works',
  imports: [CollectionCardComponent, LoadErrorComponent, LoadMore, WorkCard],
  template: `
    <h2 class="section-title" i18n>Titles</h2>
    @if (works.error(); as error) {
      <app-load-error class="mt-4 block" [message]="error" (retry)="works.load()" />
    }
    <div #list class="tiles mt-4">
      @for (card of works.items(); track card.id) {
        <app-work-card [card]="card" />
      }
    </div>
    @if (!works.items().length && !works.loading() && !works.error()) {
      <p class="text-fg-2" i18n>No public titles yet.</p>
    }
    @if (works.loading()) {
      <p class="mt-4 text-fg-2" role="status" i18n>Loading…</p>
    }
    <app-load-more [list]="works" [within]="list" label="More titles" i18n-label />
    @if (collections.items().length) {
      <h2 class="section-title mt-12" i18n>Collections</h2>
      <div #shelves class="collection-tiles mt-4" data-testid="maker-collections">
        @for (card of collections.items(); track card.id) {
          <app-collection-card [card]="card" [style.--at]="$index % 24" />
        }
      </div>
      <app-load-more [list]="collections" [within]="shelves" label="More collections" i18n-label />
    }
  `,
})
export class MakerWorks {
  private readonly http = inject(HttpClient);
  /** The ID of their profile. */
  readonly maker = input.required<string>();

  protected readonly works = pagedList<Card>({
    fetch: (cursor) =>
      this.read(`/api/makers/${encodeURIComponent(this.maker())}/works`, {}, cursor),
    noun: [$localize`title`, $localize`titles`],
  });
  // Without them the page still says who this is and what they published.
  protected readonly collections = pagedList<CollectionCard>({
    fetch: (cursor) => this.read('/api/collections', { maker: this.maker() }, cursor),
    noun: [$localize`collection`, $localize`collections`],
  });

  constructor() {
    effect(() => {
      this.maker();
      untracked(() => {
        void this.works.load();
        void this.collections.load();
      });
    });
  }

  private read<T>(url: string, params: Record<string, string>, cursor?: string): Promise<Page<T>> {
    return firstValueFrom(
      this.http.get<Page<T>>(url, {
        ...inlineErrors(),
        params: { ...params, ...(cursor && { cursor }) },
      })
    );
  }
}
