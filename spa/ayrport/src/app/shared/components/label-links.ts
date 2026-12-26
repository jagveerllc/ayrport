import { Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { PublicationKind } from '@/api/types';
import { Instance } from '@/core/instance';
import { type TitleLabels, labelKeys } from '@/core/labels';

/**
 * Links to the list of a kind, each filtered by a label: a title's own labels, or without `labels` every one of the
 * main type. Nothing without any.
 */
@Component({
  selector: 'app-label-links',
  imports: [RouterLink],
  template: `
    @if (links().length) {
      <ul class="label-links" [attr.aria-label]="name()" data-testid="labels">
        @for (label of links(); track label.key) {
          <li>
            @if (listed()) {
              <a [routerLink]="path()" [queryParams]="{ label: label.key }">{{ label.name }}</a>
            } @else {
              {{ label.name }}
            }
          </li>
        }
      </ul>
    }
  `,
})
export class LabelLinks {
  private readonly instance = inject(Instance);
  readonly kind = input.required<PublicationKind>();
  readonly labels = input<TitleLabels | null>();
  private readonly known = computed(() => this.instance.labels(this.kind()));
  protected readonly links = computed(() => {
    const labels = this.labels();
    return labels === undefined
      ? (this.known().main?.labels ?? [])
      : this.known().named(labelKeys(labels));
  });
  protected readonly name = computed(() =>
    this.labels() === undefined ? this.known().main?.name : $localize`Labels`
  );
  protected readonly listed = computed(() => this.instance.lists(this.kind()));
  protected readonly path = computed(() => this.instance.listPath(this.kind()));
}
