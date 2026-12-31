import { Component, input } from '@angular/core';
import { type Params, RouterLink } from '@angular/router';

/**
 * A row of titles with a heading, and the way to all of them. On a phone the row goes on to the side.
 *
 * `<app-shelf name="Featured" link="/artifacts">` with an `<app-title-tile>` for each title.
 */
@Component({
  selector: 'app-shelf',
  imports: [RouterLink],
  host: { class: 'shelf' },
  template: `
    <section [attr.aria-label]="name()">
      <div class="shelf-head">
        <h2 class="section-title">{{ name() }}</h2>
        @if (link(); as link) {
          <a [routerLink]="link" [queryParams]="query()"
            ><ng-container i18n>See all</ng-container><span class="sr-only"> {{ name() }}</span></a
          >
        }
      </div>
      <div [class]="all() ? 'tiles' : 'shelf-row'"><ng-content /></div>
      <ng-content select="[shelfNote]" />
    </section>
  `,
})
export class Shelf {
  readonly name = input.required<string>();
  /** The page with all of them. */
  readonly link = input<string>();
  readonly query = input<Params>({});
  /** Everything that is inside, in as many rows as it takes. */
  readonly all = input(false);
}
