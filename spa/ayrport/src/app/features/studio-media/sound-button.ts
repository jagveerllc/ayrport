import { Component, inject, input, output, signal } from '@angular/core';
import { Instance } from '@/core/instance';
import { SoundStudio, type SoundPlacement } from './sound-studio';

@Component({
  selector: 'app-sound-button',
  imports: [SoundStudio],
  template: ` @if (enabled) {
    <button
      type="button"
      class="btn btn-secondary min-h-11"
      [disabled]="disabled() && !resume()"
      (click)="open.set(true); resume.set(false)"
    >
      {{ resume() ? 'Resume sound' : 'Compose or record' }}
    </button>
    @defer (when open()) {
      @if (open()) {
        <app-sound-studio
          [visible]="!resume()"
          [disabled]="disabled()"
          [base]="base()"
          (placed)="resume.set(true); placed.emit($event)"
          (closed)="open.set(false)"
        />
      }
    }
  }`,
})
export class SoundButton {
  protected readonly enabled = inject(Instance).studioMediaEnabled;
  protected readonly resume = signal(false);
  protected readonly open = signal(false);
  readonly disabled = input(false);
  readonly base = input.required<string>();
  readonly placed = output<SoundPlacement>();
}
