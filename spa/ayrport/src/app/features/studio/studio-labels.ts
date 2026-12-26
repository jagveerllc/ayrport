import { Component, computed, inject, input, model } from '@angular/core';
import type { PublicationKind } from '@/api/types';
import { Instance } from '@/core/instance';
import { type LabelType, withLabel } from '@/core/labels';

/** The labels a publisher gives a title, from those that the operator offers for its kind. */
@Component({
  selector: 'app-studio-labels',
  host: { class: 'block space-y-5', 'data-testid': 'studio-labels' },
  template: `
    @for (type of types(); track type.key) {
      @if (type.boolean) {
        <label class="flex items-center gap-2 text-sm text-fg-2">
          <input
            type="checkbox"
            class="checkbox"
            [disabled]="disabled()"
            [checked]="labels().includes(type.labels[0].key)"
            (change)="choose(type, type.labels[$any($event.target).checked ? 0 : 1].key)"
          />
          {{ type.name }}
        </label>
      } @else {
        <label class="block text-sm font-medium text-fg">
          {{ type.name }}
          <select
            class="select mt-2"
            [disabled]="disabled()"
            (change)="choose(type, $any($event.target).value)"
          >
            <option value="">None</option>
            @for (option of type.labels; track option.key) {
              <option [value]="option.key" [selected]="labels().includes(option.key)">
                {{ option.name }}
              </option>
            }
          </select>
        </label>
      }
    }
  `,
})
export class StudioLabelsComponent {
  private readonly instance = inject(Instance);
  readonly kind = input.required<PublicationKind>();
  readonly labels = model.required<readonly string[]>();
  readonly disabled = input(false);
  private readonly known = computed(() => this.instance.labels(this.kind()));
  protected readonly types = computed(() => this.known().types);

  protected choose(type: LabelType, label: string): void {
    this.labels.set(this.known().chosen(withLabel(this.labels(), type, label || null)));
  }
}
