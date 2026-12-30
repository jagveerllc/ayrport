import { Component, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { ArtEditor, ArtEdit } from '../art-editor/art-editor';
import { SelectionSuggestions, type Offer, type SelectionSnapshot } from './selection-suggestions';

interface Proposal {
  requestId: string;
  edits: { index: number; x: number; y: number; fill?: string }[];
}

interface Review {
  source: SelectionSnapshot;
  edits: (ArtEdit & { index: number })[];
}

@Component({
  selector: 'app-layout-suggestions',
  imports: [FormsModule],
  template: ` <h3 class="font-semibold">Suggest a layout</h3>
    @if (offer(); as service) {
      <p class="mt-2 text-sm">{{ service.provider }} · {{ service.disclosure }}</p>
      <p class="my-3 text-sm">
        The brief and these positions, sizes and fill colors will be sent for review. Select up to
        16 layers.
      </p>
      @for (layer of editor().selection(); track layer.id) {
        <p class="text-sm">
          {{ $index + 1 }} · {{ layer.x }}, {{ layer.y }} · {{ layer.width }} × {{ layer.height }}
          {{ layer.fill }}
        </p>
      }
      <label class="mt-3 block"
        >Layout or palette brief
        <textarea
          class="input mt-1"
          maxlength="800"
          [(ngModel)]="brief"
          (ngModelChange)="review.set(null)"
          [disabled]="busy()"
        ></textarea>
      </label>
      <button
        type="button"
        class="btn btn-secondary my-3"
        (click)="ask(service)"
        [disabled]="
          busy() ||
          !brief.trim() ||
          !editor().selection().length ||
          editor().selection().length > 16
        "
      >
        Send selected settings
      </button>
      @if (review(); as result) {
        @if (current(result.source)) {
          <p>Proposed positions and colors</p>
          @for (change of result.edits; track change.id) {
            <p class="text-sm">
              {{ change.index + 1 }} · {{ change.x }}, {{ change.y }} {{ change.fill }}
            </p>
          }
          <button class="btn btn-primary mt-3" type="button" (click)="apply(result)">
            Apply changes
          </button>
          <button class="btn btn-secondary" type="button" (click)="review.set(null)">Reject</button>
        } @else {
          <p>The selection changed. Review a new suggestion.</p>
        }
      }
    } @else {
      <p class="my-2 text-sm">
        {{
          busy()
            ? 'Checking availability…'
            : 'Layout suggestions are unavailable. You can still edit all layers.'
        }}
      </p>
    }
    @if (error()) {
      <p role="alert" class="text-danger-fg">{{ error() }}</p>
    }`,
})
export class LayoutSuggestions extends SelectionSuggestions<ArtEdit[], Review> {
  protected readonly action = 'layout';
  readonly kind = input.required<string>();
  readonly editor = input.required<ArtEditor>();

  // Identical layer geometry at a different playhead position edits a different keyframe.
  protected override selectionKey(items: ArtEdit[]) {
    return JSON.stringify([this.editor().s.at(), items]);
  }

  protected ask(service: Offer) {
    const items = this.editor().selection();
    if (!items.length || items.length > 16) return;
    const boxes = items.map(({ x, y, width, height, fill }) => ({
      x: Math.round(x!),
      y: Math.round(y!),
      width: Math.round(width!),
      height: Math.round(height!),
      fill: fill || null,
    }));
    return this.propose<Proposal>(service, this.kind(), items, { boxes }, (result, source) => {
      if (result.edits.some((e) => !items[e.index])) throw new Error('Invalid selection');
      const edits = result.edits.map(({ index, x, y, fill }) => ({
        index,
        id: items[index].id,
        x,
        y,
        ...(fill ? { fill } : {}),
      }));
      return { source, edits };
    });
  }
  protected apply({ source, edits }: Review) {
    if (!this.current(source)) return;
    try {
      this.editor().applyEdits(
        edits.map((e) => ({ id: e.id, x: e.x, y: e.y, ...(e.fill ? { fill: e.fill } : {}) }))
      );
      this.review.set(null);
    } catch {
      this.error.set('Could not apply these changes to the selected layers.');
    }
  }
}
