import { Component, computed, inject, input } from '@angular/core';
import { ProfileName } from '@jagveerllc/platform/profiles';
import { Instance } from '@/core/instance';
import { kindName } from '@/core/kinds';
import { SaveRound } from '@/shared/titles/save-round';
import { WorkTile } from './work-tile';
import type { Card } from './works';

/** A title of any kind in a full list, with a bookmark. */
@Component({
  selector: 'app-work-card',
  imports: [ProfileName, SaveRound, WorkTile],
  host: { class: 'block min-w-0' },
  template: `
    <app-work-tile [card]="card()" [line]="line()">
      <app-save-round class="tile-save" [card]="card()" [icon]="18" />
      @if (note(); as text) {
        <p class="mt-1.5 whitespace-pre-wrap">{{ text }}</p>
      }
      @if (card().contentNotes; as notes) {
        <p class="tile-line line-clamp-2">{{ notes }}</p>
      }
      @if (bylines()) {
        @if (card().author; as author) {
          <p class="tile-line">{{ author }}</p>
        }
        @if (card().maker; as maker) {
          <app-profile-name class="mt-1" [profile]="maker" />
        }
      }
    </app-work-tile>
  `,
})
export class WorkCard {
  private readonly instance = inject(Instance);
  readonly card = input.required<Card>();
  /** Say who made it. */
  readonly bylines = input(false);
  /** What the person who made the list says about it. */
  readonly note = input('');
  /** The list has titles of several kinds, so each says which it is. */
  readonly mixed = input(false);
  protected readonly line = computed(() => {
    const { kind, labels } = this.card();
    const known = this.instance.labels(kind).brief(labels);
    return this.mixed() ? [kindName(kind), known].filter(Boolean).join(', ') : known;
  });
}
