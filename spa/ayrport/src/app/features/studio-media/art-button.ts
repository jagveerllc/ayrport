import { Component, inject, input, output, signal } from '@angular/core';
import { Instance } from '@/core/instance';
import { ArtStudio, type ArtPlacement } from './art-studio';

@Component({
  selector: 'app-art-button',
  imports: [ArtStudio],
  template: ` @if (enabled) {
    <button
      type="button"
      class="btn btn-secondary min-h-11"
      [disabled]="disabled() && !resume()"
      (click)="open.set(true); resume.set(false)"
    >
      {{ resume() ? 'Resume artwork' : 'Create artwork or use library' }}
    </button>
    @defer (when open()) {
      @if (open()) {
        <app-art-studio
          [visible]="!resume()"
          [disabled]="disabled()"
          [base]="base()"
          [kind]="kind()"
          [destination]="destination()"
          [pictures]="pictures()"
          [full]="full()"
          (placed)="resume.set(true); placed.emit($event)"
          (closed)="open.set(false)"
        />
      }
    }
  }`,
})
export class ArtButton {
  protected readonly enabled = inject(Instance).studioMediaEnabled;
  protected readonly resume = signal(false);
  protected readonly open = signal(false);
  readonly disabled = input(false);
  readonly pictures = input<string[]>([]);
  readonly full = input(false);
  readonly base = input.required<string>();
  readonly kind = input.required<string>();
  readonly destination = input.required<string>();
  readonly placed = output<ArtPlacement>();
}
