import { HttpClient, httpResource } from '@angular/common/http';
import { Component, computed, effect, inject, input, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { LoadMore, type Page, pagedList } from '@jagveerllc/platform/lists';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';
import type { Listing } from '../works/collections.page';
import { WorkCard } from '../works/work-card';
import type { Card } from '../works/works';

/** What everyone can open of one person or Team: their titles, newest first, and their collections. */
@Component({
  selector: 'app-maker-works',
  imports: [LoadErrorComponent, LoadMore, RouterLink, WorkCard],
  template: `
    <h2 class="section-title" i18n>Titles</h2>
    @if (works.error(); as error) {
      <app-load-error class="mt-4 block" [message]="error" (retry)="works.load()" />
    }
    <div #list class="tiles mt-4">
      @for (card of works.items(); track card.id) {
        <app-work-card [card]="card" [mixed]="true" />
      }
    </div>
    @if (!works.items().length && !works.loading() && !works.error()) {
      <p class="text-fg-2" i18n>No public titles yet.</p>
    }
    @if (works.loading()) {
      <p class="mt-4 text-fg-2" role="status" i18n>Loading…</p>
    }
    <app-load-more [list]="works" [within]="list" label="More titles" i18n-label />
    @if (collections().length) {
      <h2 class="section-title mt-12" i18n>Collections</h2>
      <ul class="rows mt-4" data-testid="maker-collections">
        @for (row of collections(); track row.id) {
          <li>
            <a class="rows-link" [routerLink]="['/collections', row.id]">
              <span class="rows-name">{{ row.title }}</span>
              <span class="rows-text line-clamp-2">{{ row.introduction }}</span>
            </a>
          </li>
        }
      </ul>
    }
  `,
})
export class MakerWorks {
  private readonly http = inject(HttpClient);
  /** The ID of their profile. */
  readonly maker = input.required<string>();

  protected readonly works = pagedList<Card>({
    fetch: (cursor) =>
      firstValueFrom(
        this.http.get<Page<Card>>('/api/works', {
          ...inlineErrors(),
          params: { maker: this.maker(), ...(cursor && { cursor }) },
        })
      ),
    noun: [$localize`title`, $localize`titles`],
  });
  // Without them the page still says who this is and what they published.
  private readonly shared = httpResource<Listing[]>(() => ({
    url: '/api/collections',
    params: { maker: this.maker() },
    ...inlineErrors(),
  }));
  protected readonly collections = computed(() =>
    this.shared.hasValue() ? this.shared.value() : []
  );

  constructor() {
    effect(() => {
      this.maker();
      untracked(() => void this.works.load());
    });
  }
}
