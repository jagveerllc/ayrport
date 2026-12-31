import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type Purchase, priceLine } from './buy';

/**
 * A title in a list: its cover, its name and one line about it. The cover goes inside, and so does what a list adds to
 * each title, with `tileExtra`.
 *
 * `<app-title-tile [link]="path" [name]="card.title" [language]="card.language" [line]="genre"><app-cover [card]="card" /></app-title-tile>`
 */
@Component({
  selector: 'app-title-tile',
  imports: [RouterLink],
  host: { class: 'tile' },
  template: `
    <div class="tile-cover"><ng-content /></div>
    <h3>
      <a [routerLink]="link()" [attr.lang]="language()">{{ name() }}</a>
    </h3>
    @if (line()) {
      <p class="tile-line">{{ line() }}</p>
    }
    @if (price()) {
      <p class="tile-price">{{ price() }}</p>
    }
    <ng-content select="[tileExtra]" />
  `,
})
export class TitleTile {
  readonly link = input.required<string | readonly string[]>();
  readonly name = input.required<string>();
  /** The language of the name, for a screen reader. */
  readonly language = input<string | null>();
  readonly line = input('');
  /** What it costs someone who hasn't bought it. */
  readonly purchase = input<Purchase | null>();
  protected readonly price = computed(() => priceLine(this.purchase()));
}
