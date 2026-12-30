import { artifactLine } from '@/core/artifact';
import { Component, computed, input } from '@angular/core';
import { TitleTile } from '@/shared/titles/title-tile';
import { WorkCover } from './work-cover';
import { type Card, workPath } from './works';

/** A title of any kind in a list: `<app-work-tile [card]="card" line="Synthwave" />`. */
@Component({
  selector: 'app-work-tile',
  imports: [TitleTile, WorkCover],
  host: { class: 'block min-w-0' },
  template: `
    <app-title-tile
      [link]="path()"
      [name]="card().title"
      [line]="summary()"
      [purchase]="card().purchase"
    >
      <app-work-cover [card]="card()" />
      <ng-container tileExtra>
        @if (card().remixCredit; as credit) {
          <p class="tile-line" i18n>
            Original creator · <bdi>{{ credit }}</bdi>
          </p>
        }
        <ng-content />
      </ng-container>
    </app-title-tile>
  `,
})
export class WorkTile {
  readonly card = input.required<Card>();
  /** What stands under the name. */
  readonly line = input('');
  protected readonly summary = computed(() => {
    const artifact = this.card().artifact;
    return artifact ? artifactLine(artifact) : this.line();
  });
  protected readonly path = computed(() => workPath(this.card()));
}
