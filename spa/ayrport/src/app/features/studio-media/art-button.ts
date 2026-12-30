import { Component, inject, input, output, signal } from '@angular/core';
import { Instance } from '@/core/instance';
import type { ArtExport } from '../art-editor/art-editor';
import { ArtStudio } from './art-studio';

@Component({
  selector: 'app-art-button',
  imports: [ArtStudio],
  template: ` @if (enabled && !disabled()) {
    <button type="button" class="btn btn-secondary min-h-11" (click)="open.set(true)">
      Create artwork or use library
    </button>
    @defer (when open()) {
      @if (open()) {
        <app-art-studio
          [base]="base()"
          [kind]="kind()"
          [destination]="destination()"
          (placed)="placed.emit($event)"
          (closed)="open.set(false)"
        />
      }
    }
  }`,
})
export class ArtButton {
  protected readonly enabled = inject(Instance).studioMediaEnabled;
  protected readonly open = signal(false);
  readonly disabled = input(false);
  readonly base = input.required<string>();
  readonly kind = input.required<string>();
  readonly destination = input.required<string>();
  readonly placed = output<ArtExport>();
}
