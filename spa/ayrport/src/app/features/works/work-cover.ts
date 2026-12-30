import { Component, input } from '@angular/core';
import { TitleColor } from '@/shared/titles/title-color';
import { ArtImage, type Card } from './works';

@Component({
  selector: 'app-work-cover',
  imports: [ArtImage, TitleColor],
  host: { '[attr.data-medium]': 'card().kind' },
  template: `
    @if (card().coverUrl; as url) {
      <app-art-image [url]="url" [alt]="card().alt ?? ''" />
    } @else {
      <div class="own" [appTitleColor]="card().color">
        <p dir="auto" [attr.lang]="card().language">{{ card().title }}</p>
      </div>
    }
  `,
  styles: `
    :host {
      position: relative;
      display: grid;
      overflow: hidden;
      container-type: inline-size;
      background: var(--color-surface-2);
    }
    .own {
      height: 100%;
      display: grid;
      place-items: center;
      background: var(--title, var(--color-surface-2));
      color: var(--title-words, var(--color-fg));
    }
    app-art-image {
      position: absolute;
      inset: 0;
    }
    /* The letters follow the card's width, so that five whole lines fit on any of them. */
    p {
      display: -webkit-box;
      place-self: start;
      margin: 9cqi;
      overflow: hidden;
      font-size: clamp(0.8rem, 9.5cqi, 1.75rem);
      font-weight: 600;
      letter-spacing: -0.01em;
      line-height: 1.3;
      white-space: pre-wrap;
      -webkit-box-orient: vertical;
      -webkit-line-clamp: 5;
    }
  `,
})
export class WorkCover {
  readonly card = input.required<Card>();
}
