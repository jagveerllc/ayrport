import { artifactLine } from '@/core/artifact';
import { Component, computed, inject, input } from '@angular/core';
import { Instance } from '@/core/instance';
import { TitleTile } from '@/shared/titles/title-tile';
import { CoverComponent } from './cover';
import { type WorkView, needsNotice, workPath } from './work-view';

/** A work in a list of works. What a list adds to each work goes inside: `<app-catalog-tile …><button …></app-catalog-tile>`. */
@Component({
  selector: 'app-catalog-tile',
  imports: [CoverComponent, TitleTile],
  host: { class: 'block min-w-0' },
  template: `
    <app-title-tile
      [link]="path()"
      [name]="work().title"
      [language]="work().language"
      [line]="line()"
      [purchase]="work().purchase"
    >
      <app-cover [card]="work()" />
      <ng-container tileExtra>
        @if (notes(); as notes) {
          <p class="tile-line" [attr.lang]="work().language">{{ notes }}</p>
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
  protected readonly notes = computed(
    () => needsNotice(this.work()) && this.work().content?.notes.join(' · ')
  );
  protected readonly path = computed(() => workPath(this.work()));
  protected readonly line = computed(() => {
    const work = this.work();
    if (needsNotice(work)) return $localize`Mature themes`;
    return artifactLine(work, this.labels.brief(work.labels));
  });
}
