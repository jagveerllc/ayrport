import { Component, input, output } from '@angular/core';

/** Commit once per edit, keeping partially typed negatives out of project history. */
@Component({
  selector: 'app-course-number',
  template: ` <label class="label"
    >{{ label() }}
    <input
      class="input min-h-11"
      type="number"
      step="1"
      [min]="min()"
      [max]="max()"
      [value]="value()"
      #field
      (change)="commit(field)"
    />
  </label>`,
})
export class CourseNumber {
  readonly label = input.required<string>();
  readonly value = input.required<number>();
  readonly min = input.required<number>();
  readonly max = input.required<number>();
  readonly edit = output<number>();
  protected commit(field: HTMLInputElement) {
    const value = field.valueAsNumber;
    if (!Number.isSafeInteger(value)) field.value = String(this.value());
    else if (value !== this.value()) this.edit.emit(value);
  }
}
