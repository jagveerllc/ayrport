import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '@/shared/components/icon';

const range = (from: number, to: number) =>
  Array.from({ length: to - from + 1 }, (_, i) => from + i);

/** The numbers to show, with `null` for those left out. From eight pages on there are always seven, so nothing moves. */
export function pageNumbers(page: number, pages: number): (number | null)[] {
  if (pages <= 7) return range(1, pages);
  if (page <= 4) return [...range(1, 5), null, pages];
  if (page >= pages - 3) return [1, null, ...range(pages - 4, pages)];
  return [1, null, page - 1, page, page + 1, null, pages];
}

/** The pages of a list, as links to the same address with another `page`. The first page has none. */
@Component({
  selector: 'app-studio-pager',
  imports: [Icon, RouterLink],
  template: `
    <nav [attr.aria-label]="label()">
      <ul class="pages">
        <li>
          <a
            class="btn btn-ghost"
            role="link"
            aria-label="Previous page"
            [routerLink]="page() > 1 ? [] : null"
            [queryParams]="to(page() - 1)"
            queryParamsHandling="merge"
            [attr.aria-disabled]="page() > 1 ? null : true"
          >
            <app-icon name="left" />
          </a>
        </li>
        @for (number of numbers(); track number ?? -$index) {
          <li>
            @if (number) {
              <a
                class="btn btn-ghost"
                [attr.aria-label]="'Page ' + number"
                [attr.aria-current]="number === page() ? 'page' : null"
                [routerLink]="[]"
                [queryParams]="to(number)"
                queryParamsHandling="merge"
                >{{ number }}</a
              >
            } @else {
              <span class="btn" aria-hidden="true">…</span>
            }
          </li>
        }
        <li>
          <a
            class="btn btn-ghost"
            role="link"
            aria-label="Next page"
            [routerLink]="page() < pages() ? [] : null"
            [queryParams]="to(page() + 1)"
            queryParamsHandling="merge"
            [attr.aria-disabled]="page() < pages() ? null : true"
          >
            <app-icon name="right" />
          </a>
        </li>
      </ul>
    </nav>
  `,
})
export class StudioPager {
  readonly page = input.required<number>();
  readonly pages = input.required<number>();
  /** Tells this one from another of the same list. */
  readonly label = input.required<string>();
  protected readonly numbers = computed(() => pageNumbers(this.page(), this.pages()));

  protected to(page: number) {
    return { page: page > 1 ? page : null };
  }
}
