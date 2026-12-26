import { Component, input, model } from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { Suitability } from '@/api/types';

/** Who a game or story is for, and its content notes. */
@Component({
  selector: 'app-studio-content-label',
  host: { class: 'block' },
  imports: [FormsModule],
  template: `
    <label class="block text-sm font-medium text-fg" for="suitability">Audience suitability</label>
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
        {{ story() ? 'Readers' : 'Players' }} confirm the notes before this {{ kind() }} opens. The
        catalog lists it only for people who ask for mature themes, and Explore leaves it out.
      </p>
    }
    <label class="mt-5 block text-sm font-medium text-fg" for="content-notes"
      >Content notes {{ suitability() === 'mature' ? '(required)' : '(optional)' }}</label
    >
    <textarea
      class="textarea mt-2"
      id="content-notes"
      rows="2"
      maxlength="500"
      placeholder="Describe sensitive themes without revealing the ending."
      [required]="suitability() === 'mature'"
      [disabled]="disabled()"
      [ngModelOptions]="{ standalone: true }"
      [(ngModel)]="notes"
    ></textarea>
  `,
})
export class StudioContentLabelComponent {
  readonly suitability = model.required<Suitability>();
  readonly notes = model.required<string>();
  readonly story = input(false);
  readonly disabled = input(false);
  protected kind = () => (this.story() ? 'story' : 'game');
}
