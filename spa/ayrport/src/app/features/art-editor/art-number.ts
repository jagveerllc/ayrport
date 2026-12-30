import { Component, input, output } from '@angular/core';

@Component({
  selector: 'app-art-number',
  template: `
    <label>
      <span>{{ label() }}</span>
      <input
        #field
        type="number"
        [value]="rounded()"
        [attr.min]="min()"
        [attr.max]="max()"
        [step]="step()"
        (change)="update(field)"
      />
    </label>
  `,
  styles: `
    :host {
      display: block;
      min-width: 0;
    }
    label {
      display: grid;
      gap: 0.25rem;
      font-size: 0.75rem;
      color: var(--color-fg-2);
    }
    input {
      width: 100%;
      min-width: 0;
      background: var(--color-surface-3);
      color: var(--color-fg);
      border-radius: 0.625rem;
      padding: 0.45rem 0.5rem;
      font-size: 0.875rem;
      font-variant-numeric: tabular-nums;
    }
  `,
})
export class ArtNumber {
  readonly label = input.required<string>();
  readonly value = input.required<number>();
  readonly min = input<number>();
  readonly max = input<number>();
  readonly step = input<number | string>('any');
  readonly commit = output<number>();
  rounded() {
    return Math.round(this.value() * 100) / 100;
  }
  update(input: HTMLInputElement) {
    const value = input.valueAsNumber;
    if (Number.isFinite(value)) this.commit.emit(value);
    // A rejected change leaves the signal untouched, so explicitly restore the prior display.
    input.value = String(this.rounded());
  }
}
