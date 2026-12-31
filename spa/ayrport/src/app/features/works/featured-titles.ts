import { HttpClient } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { Page } from '@jagveerllc/platform/lists';
import { catchError, finalize, map, of } from 'rxjs';
import { Shelf } from '@/shared/titles/shelf';
import type { WorkView } from './work-view';
import { CatalogTile } from './catalog-tile';

const MAX_SHOWN = 8;

/** What the operators chose for the top of the list. Without any, or when it doesn't load, nothing shows. */
@Component({
  selector: 'app-featured-titles',
  imports: [CatalogTile, Shelf],
  template: `
    @if (titles().length) {
      <app-shelf class="mt-0! mb-10" name="Featured" i18n-name data-testid="featured">
        @for (title of titles(); track title.id) {
          <app-catalog-tile [work]="title" />
        }
      </app-shelf>
    }
  `,
})
export class FeaturedTitles {
  /** It is known whether there are any. */
  readonly settled = signal(false);
  protected readonly titles = toSignal(
    inject(HttpClient)
      .get<Page<WorkView>>('/api/works?featured=true&sort=new', inlineErrors())
      .pipe(
        map(({ items }) => items.slice(0, MAX_SHOWN)),
        catchError(() => of<WorkView[]>([])),
        finalize(() => this.settled.set(true))
      ),
    { initialValue: [] }
  );
}
