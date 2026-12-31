import { Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Instance } from '@/core/instance';
import type { TitleLabels } from '@/core/labels';
import { BackLink } from '@/core/page-history';

/** What a title is, in one line: "Artifact, Racing". The label leads to the titles like it, and the first part back to the list as it was left. */
@Component({
  selector: 'app-title-line',
  imports: [BackLink, RouterLink],
  host: { class: 'block' },
  template: `
    @if (listed) {
      <a class="hover:underline" [appBack]="path" i18n>Artifact</a>
      @if (label(); as label) {
        <span>, </span>
        <a class="hover:underline" [routerLink]="path" [queryParams]="{ label: label.key }">{{
          label.name
        }}</a>
      }
    } @else {
      <span i18n>Artifact</span>
      @if (label(); as label) {
        <span>, {{ label.name }}</span>
      }
    }
    @for (fact of facts(); track fact) {
      <span>, {{ fact }}</span>
    }
  `,
})
export class TitleLine {
  private readonly instance = inject(Instance);
  readonly labels = input<TitleLabels | null>();
  /** What else there is to say, such as how long it takes. */
  readonly facts = input<readonly string[]>([]);
  protected readonly label = computed(() => {
    const type = this.instance.labels.main;
    const value = type && this.labels()?.[type.key];
    return type?.labels.find(({ key }) => key === `${type.key}:${value}`);
  });
  protected readonly listed = this.instance.lists;
  protected readonly path = this.instance.listPath;
}
