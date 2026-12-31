import { artifactLine } from '@/core/artifact';
import { Component, computed, inject, input } from '@angular/core';
import { Instance } from '@/core/instance';
import { TitleTile } from '@/shared/titles/title-tile';
import { CoverComponent } from './cover';
import { type WorkView, needsNotice } from './work-view';

/** A work in a list of works. What a list adds to each work goes inside: `<app-catalog-tile …><button …></app-catalog-tile>`. */
@Component({
  selector: 'app-catalog-tile',
  imports: [CoverComponent, TitleTile],
  host: { class: 'block min-w-0' },
  template: `
    <app-title-tile
      [link]="['/artifacts', work().id]"
      [name]="work().title"
      [line]="line()"
      [purchase]="work().purchase"
    >
      <app-cover [card]="work()" />
      <ng-container tileExtra>
        @if (notes(); as notes) {
          <p class="tile-line">{{ notes }}</p>
        }
        <ng-content />
      </ng-container>
    </app-title-tile>
  `,
})
export class CatalogTile {
  private readonly labels = inject(Instance).labels;
  readonly work = input.required<WorkView>();
  /** What to know before opening it. */
  protected readonly notes = computed(() => needsNotice(this.work()) && this.work().contentNotes);
  protected readonly line = computed(() => {
    const work = this.work();
    if (needsNotice(work)) return $localize`Mature themes`;
    const label = this.labels.brief(work.labels);
    return work.artifact ? artifactLine(work.artifact, label) : label;
  });
}
