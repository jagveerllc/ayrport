import { artifactLine } from '@/core/artifact';
import { HttpClient } from '@angular/common/http';
import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { Shelf } from '@/shared/titles/shelf';
import { TitleTile } from '@/shared/titles/title-tile';
import { CoverComponent } from './cover';
import { type WorkView, workPath } from './work-view';

/** "More like this": other public works that share a label of the main type. Shows nothing when there are none or they can't load. */
@Component({
  selector: 'app-similar-works',
  imports: [CoverComponent, Shelf, TitleTile],
  template: `
    @if (works().length > 0) {
      <app-shelf name="More like this" i18n-name data-testid="similar-works">
        @for (work of works(); track work.id) {
          <app-title-tile
            [link]="path(work)"
            [name]="work.title"
            [language]="work.language"
            [line]="line(work) || labels.brief(work.labels)"
            [purchase]="work.purchase"
          >
            <app-cover [card]="work" />
          </app-title-tile>
        }
      </app-shelf>
    }
  `,
})
export class SimilarWorksComponent {
  private readonly http = inject(HttpClient);
  readonly workId = input.required<string>();
  protected readonly works = signal<WorkView[]>([]);
  protected readonly line = artifactLine;
  protected readonly path = workPath;
  protected readonly labels = inject(Instance).labels;

  constructor() {
    effect(() => {
      const id = this.workId();
      this.works.set([]);
      untracked(() => void this.load(id));
    });
  }

  private async load(id: string): Promise<void> {
    try {
      const works = await firstValueFrom(
        this.http.get<WorkView[]>(`/api/works/${encodeURIComponent(id)}/similar`, inlineErrors())
      );
      if (id === this.workId()) this.works.set(works);
    } catch {
      // A convenience on the page.
    }
  }
}
