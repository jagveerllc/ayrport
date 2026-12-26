import { Component, input } from '@angular/core';
import { TitleColor } from '@/shared/titles/title-color';
import { ArtImage, type Card } from './works';

/** The bars of a track that has no picture. */
const WAVE = [
  33, 18, 43, 60, 26, 38, 72, 58, 44, 18, 44, 70, 89, 73, 50, 22, 55, 34, 40, 20, 38, 22, 14,
];

/** What a list shows of a work: its picture or, on the colour of its page, the first lines of a poem or a wave for music. */
@Component({
  selector: 'app-work-cover',
  imports: [ArtImage, TitleColor],
  host: { '[attr.data-medium]': 'card().kind' },
  template: `
    @if (card().coverUrl; as url) {
      <app-art-image [url]="url" [alt]="card().alt ?? ''" />
      @if (card().kind === 'image' && (card().animated || (card().fileCount ?? 0) > 1)) {
        <span class="format">
          @if (card().animated) {
            <span i18n>Animated</span>
          }
          @if ((card().fileCount ?? 0) > 1) {
            <span i18n>{{ card().fileCount }} files</span>
          }
        </span>
      }
    } @else {
      <div class="own" [appTitleColor]="card().color">
        @if (card().kind === 'track') {
          <svg viewBox="0 0 200 96" aria-hidden="true">
            @for (line of wave; track $index) {
              <rect
                [attr.x]="9 + $index * 8"
                [attr.y]="48 - line / 2"
                width="3"
                rx="1.5"
                [attr.height]="line"
                fill="currentColor"
              />
            }
          </svg>
        } @else {
          <p
            dir="auto"
            [attr.lang]="card().language"
            [textContent]="card().excerpt || card().title"
          ></p>
        }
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
    .format {
      position: absolute;
      left: 0.55rem;
      bottom: 0.55rem;
      display: flex;
      gap: 0.5rem;
      flex-wrap: wrap;
      max-width: calc(100% - 1.1rem);
      background: #000;
      color: #fff;
      border-radius: 999px;
      font-size: 0.8125rem;
      font-weight: 600;
      padding: 0.2rem 0.625rem;
    }
    svg {
      max-width: 76%;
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
  protected readonly wave = WAVE;
}
