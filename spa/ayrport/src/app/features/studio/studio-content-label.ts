import { Component, computed, input, model } from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { PublicationKind, Suitability } from '@/api/types';
import { WORDS, isNative } from './studio-game';

/** Who a title is for, and its content notes. A poem, graphic or track is always for everyone. */
@Component({
  selector: 'app-studio-content-label',
  host: { class: 'block' },
  imports: [FormsModule],
  template: `
    @if (!general()) {
      <label class="block text-sm font-medium text-fg" for="suitability"
        >Audience suitability</label
      >
      <select
        id="suitability"
        class="select mt-2"
        aria-describedby="suitability-help"
        [disabled]="disabled()"
        [ngModelOptions]="{ standalone: true }"
        [(ngModel)]="suitability"
      >
        <option value="general">General audience</option>
        <option value="mature">Mature themes</option>
      </select>
      <p id="suitability-help" class="mt-2 text-xs text-fg-3">
        Keep covers and listings suitable for everyone. Material requiring age verification is
        ineligible.
      </p>
      @if (suitability() === 'mature') {
        <p role="status" class="mt-2 text-xs text-warning-fg">
          {{ words().people }} confirm the notes before this {{ words().name }} opens. The catalog
          and Explore show it only to people who ask for mature themes.
        </p>
      }
    }
    <label class="block text-sm font-medium text-fg" [class.mt-5]="!general()" for="content-notes"
      >Content notes {{ suitability() === 'mature' ? '(required)' : '(optional)' }}</label
    >
    <textarea
      class="textarea mt-2"
      id="content-notes"
      rows="2"
      maxlength="500"
      [placeholder]="
        general()
          ? 'Anything people should know first?'
          : 'Describe sensitive themes without revealing the ending.'
      "
      [required]="suitability() === 'mature'"
      [disabled]="disabled()"
      [ngModelOptions]="{ standalone: true }"
      [(ngModel)]="notes"
    ></textarea>
    @if (general()) {
      <p class="mt-1 text-xs text-fg-3">It has to be suitable for everyone.</p>
    }
  `,
})
export class StudioContentLabelComponent {
  readonly kind = input.required<PublicationKind>();
  readonly suitability = model.required<Suitability>();
  readonly notes = model.required<string>();
  readonly disabled = input(false);
  protected readonly general = computed(() => isNative(this.kind()));
  protected readonly words = computed(() => WORDS[this.kind()]);
}
