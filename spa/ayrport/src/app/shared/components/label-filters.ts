import { Component, computed, inject, input, model } from '@angular/core';
import type { PublicationKind } from '@/api/types';
import { Instance } from '@/core/instance';
import { type LabelType, withLabel } from '@/core/labels';

/** The main label type as a row of buttons above a list. */
@Component({
  selector: 'app-label-buttons',
  host: { class: 'block' },
  template: `
    @if (type(); as main) {
      <div class="chips" role="group" [attr.aria-label]="main.name" data-testid="label-buttons">
        <button
          type="button"
          class="chip"
          [attr.aria-pressed]="!label()"
          (click)="choose(null)"
          i18n="everything|"
        >
          All
        </button>
        @for (option of main.labels; track option.key) {
          <button
            type="button"
            class="chip"
            [attr.aria-pressed]="label() === option.key"
            (click)="choose(option.key)"
          >
            {{ option.name }}
          </button>
        }
      </div>
    }
  `,
})
export class LabelButtons {
  private readonly instance = inject(Instance);
  readonly kind = input.required<PublicationKind>();
  readonly chosen = model.required<readonly string[]>();
  protected readonly type = computed(() => this.instance.labels(this.kind()).main);
  protected readonly label = computed(
    () => this.type()?.labels.find(({ key }) => this.chosen().includes(key))?.key
  );

  protected choose(label: string | null): void {
    this.chosen.set(withLabel(this.chosen(), this.type()!, label));
  }
}

/** A choice for each label type of a kind that `<app-label-buttons>` doesn't have, beside the other filters of a list. */
@Component({
  selector: 'app-label-selects',
  host: { class: 'contents' },
  template: `
    @for (type of types(); track type.key) {
      <label class="min-w-0">
        <span [class.sr-only]="!named()">{{ type.name }}</span>
        <select
          class="select"
          [attr.data-testid]="'label-' + type.key"
          (change)="choose(type, $any($event.target).value)"
        >
          <option value="" [selected]="!label(type)">{{ named() ? any : all(type) }}</option>
          @for (option of type.labels; track option.key) {
            <option [value]="option.key" [selected]="label(type) === option.key">
              {{ named() || !type.boolean ? option.name : type.name + ': ' + option.name }}
            </option>
          }
        </select>
      </label>
    }
  `,
})
export class LabelSelects {
  private readonly instance = inject(Instance);
  readonly kind = input.required<PublicationKind>();
  readonly chosen = model.required<readonly string[]>();
  /** Write each type's name above its choice. Otherwise the choice says it. */
  readonly named = input(false);
  private readonly labels = computed(() => this.instance.labels(this.kind()));
  protected readonly types = computed(() => this.labels().types);
  protected readonly main = computed(() => this.labels().main);
  protected readonly any = $localize`Any`;

  protected all(type: LabelType): string {
    return $localize`${type.name}:type:: any`;
  }

  protected label(type: LabelType): string | undefined {
    return type.labels.find(({ key }) => this.chosen().includes(key))?.key;
  }

  protected choose(type: LabelType, label: string): void {
    this.chosen.set(withLabel(this.chosen(), type, label || null));
  }
}
