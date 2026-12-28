import { Component, computed, inject, input } from '@angular/core';
import { type Params, RouterLink } from '@angular/router';
import { profileName } from '@jagveerllc/platform/profiles';
import { SaveRound } from '@/shared/titles/save-round';
import { TitleColor } from '@/shared/titles/title-color';
import { CollectionImage } from './collection-image';
import {
  type CollectionCard,
  SavedCollections,
  audienceName,
  colorOf,
  isOpen,
  titleCount,
} from './collections';

/**
 * A collection in a list, inside `.collection-tiles`: its cover, which fades into its color, its name, and a few of the
 * titles inside, which spread like a hand of cards under the pointer.
 */
@Component({
  selector: 'app-collection-card',
  imports: [CollectionImage, RouterLink, SaveRound, TitleColor],
  host: { '[class.lead]': 'lead()' },
  template: `
    <article class="collection-card" [appTitleColor]="color()">
      <div class="collection-cover" aria-hidden="true">
        @if (card().cover; as cover) {
          <app-collection-image [url]="cover.url" [open]="open()" [eager]="lead()" />
        }
        @if (card().peek.length) {
          <div class="collection-peek">
            @for (work of card().peek; track work.id) {
              <app-collection-image [url]="work.imageUrl" [open]="open()" />
            }
          </div>
        }
      </div>
      <div class="collection-words">
        <h3 class="heavy">
          <a [routerLink]="link() ?? ['/collections', card().id]" [queryParams]="query()">{{
            card().title
          }}</a>
        </h3>
        @if (lead() && card().introduction) {
          <p class="collection-about">{{ card().introduction }}</p>
        }
        <p class="collection-facts">{{ facts() }}</p>
      </div>
      @if (!still()) {
        <app-save-round class="collection-save" [card]="card()" [within]="saves" [icon]="18" />
      }
    </article>
  `,
})
export class CollectionCardComponent {
  protected readonly saves = inject(SavedCollections);
  readonly card = input.required<CollectionCard>();
  /** The first one of a page, with more room and its introduction. */
  readonly lead = input(false);
  /** Where it leads instead of to its page. */
  readonly link = input<readonly unknown[]>();
  readonly query = input<Params>();
  /** Only a picture of it: nothing to press but its name. */
  readonly still = input(false);
  protected readonly color = computed(() => colorOf(this.card()));
  protected readonly open = computed(() => isOpen(this.card()));
  protected readonly facts = computed(() => {
    const { works, hidden, mine, visibility, maker } = this.card();
    const whose = hidden
      ? $localize`Hidden by a moderator`
      : mine && visibility !== 'public'
        ? audienceName(visibility)
        : maker && profileName(maker);
    return [titleCount(works), whose].filter(Boolean).join(' · ');
  });
}
