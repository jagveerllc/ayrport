import { Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { PublicationKind } from '@/api/types';
import { Instance } from '@/core/instance';
import { kindName } from '@/core/kinds';
import type { TitleLabels } from '@/core/labels';
import { BackLink } from '@/core/page-history';

/** What a title is, in one line: "Game, Racing". Each part leads to the titles like it, and the kind back to its list as it was left. */
@Component({
  selector: 'app-kind-line',
  imports: [BackLink, RouterLink],
  host: { class: 'block' },
  template: `
    @if (listed()) {
      <a class="hover:underline" [appBack]="path()">{{ kind() }}</a>
      @if (label(); as label) {
        <span>, </span>
        <a class="hover:underline" [routerLink]="path()" [queryParams]="{ label: label.key }">{{
          label.name
        }}</a>
      }
    } @else {
      <span>{{ kind() }}</span>
      @if (label(); as label) {
        <span>, {{ label.name }}</span>
      }
    }
    @for (fact of facts(); track fact) {
      <span>, {{ fact }}</span>
    }
  `,
})
export class KindLine {
  private readonly instance = inject(Instance);
  readonly of = input.required<PublicationKind>();
  readonly labels = input<TitleLabels | null>();
  /** What else there is to say, such as how long it takes. */
  readonly facts = input<readonly string[]>([]);
  protected readonly kind = computed(() => kindName(this.of()));
  protected readonly label = computed(() => {
    const labels = this.instance.labels(this.of());
    const type = labels.main;
    const value = type && this.labels()?.[type.key];
    return type?.labels.find(({ key }) => key === `${type.key}:${value}`);
  });
  protected readonly listed = computed(() => this.instance.lists(this.of()));
  protected readonly path = computed(() => this.instance.listPath(this.of()));
}
