import { Component, computed, input, output } from '@angular/core';
import { type Mix, frames, seconds } from './sound-project';

@Component({
  selector: 'app-sound-number',
  styleUrl: './sound-controls.css',
  template: `<label
    >{{ label() }}
    <input
      type="number"
      [min]="min()"
      [max]="max()"
      [step]="time() ? 'any' : 1"
      [value]="display()"
      (change)="submit($event.target)"
    />
  </label>`,
})
export class SoundNumber {
  readonly label = input.required<string>();
  readonly value = input.required<number>();
  readonly time = input(false);
  readonly min = input(0);
  readonly max = input(900);
  readonly edit = output<number>();
  readonly display = computed(() =>
    this.time() ? Number(seconds(this.value()).toFixed(5)) : this.value()
  );

  submit(input: HTMLInputElement) {
    const value = input.valueAsNumber;
    const valid = input.reportValidity();
    // A refused edit must not leave an invalid value on screen.
    input.value = String(this.display());
    if (Number.isFinite(value) && valid) {
      this.edit.emit(this.time() ? frames(value) : value);
    }
  }
}

@Component({
  selector: 'app-sound-mix',
  imports: [SoundNumber],
  styleUrl: './sound-controls.css',
  template: `<div class="row">
    <app-sound-number
      label="Gain %"
      [value]="value().gain"
      [max]="200"
      (edit)="adjust.emit({ gain: $event })"
    />
    <app-sound-number
      label="Pan L / R"
      [value]="value().pan"
      [min]="-100"
      [max]="100"
      (edit)="adjust.emit({ pan: $event })"
    />
    <button
      type="button"
      [attr.aria-pressed]="value().mute"
      (click)="adjust.emit({ mute: !value().mute })"
    >
      Mute
    </button>
    <button
      type="button"
      [attr.aria-pressed]="value().solo"
      (click)="adjust.emit({ solo: !value().solo })"
    >
      Solo
    </button>
    <button type="button" (click)="stem.emit()">Save stem WAV</button>
  </div>`,
})
export class SoundMix {
  readonly value = input.required<Mix>();
  readonly adjust = output<Partial<Mix>>();
  readonly stem = output<void>();
}
