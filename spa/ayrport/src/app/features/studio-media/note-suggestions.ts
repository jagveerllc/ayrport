import { Component, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage } from '@jagveerllc/platform/http';
import type { SoundEditor } from '../sound-editor/sound-editor';
import type { SoundNote, SoundSelection } from '../sound-editor/sound-project';
import { SelectionSuggestions, type Offer } from './selection-suggestions';

interface Proposal {
  requestId: string;
  notes: SoundNote[];
}
interface Review {
  revision: number;
  selection: SoundSelection;
  notes: SoundNote[];
  credit: string;
}

@Component({
  selector: 'app-note-suggestions',
  imports: [FormsModule],
  template: `<h3 class="font-semibold">Suggest original notes</h3>
    @if (offer(); as service) {
      <p>{{ service.provider }} · {{ service.disclosure }}</p>
      @let score = editor().selection();
      <p class="my-2">Send only the brief and these settings, unlocked notes and bar locks.</p>
      <p>
        {{ score.instrument }} · {{ score.bpm }} bpm · bars {{ score.firstBar }}–{{ score.lastBar }}
      </p>
      <p>Locked bars {{ score.lockedBars.join(', ') || 'none' }}</p>
      <details>
        <summary>{{ score.notes.length }} notes to send</summary>
        @for (n of score.notes; track $index) {
          <p>
            Bar {{ n.bar }} · step {{ n.step }} · MIDI {{ n.pitch }} × {{ n.length }} · velocity
            {{ n.velocity }}
          </p>
        }
      </details>
      <label class="my-2 block"
        >Describe an original pattern
        <textarea
          class="input"
          [(ngModel)]="brief"
          [disabled]="busy()"
          (ngModelChange)="review.set(null)"
          maxlength="800"
        ></textarea>
      </label>
      @if (!available(score)) {
        <p>
          Choose up to eight bars with at least one unlocked bar and no more than 96 unlocked notes.
        </p>
      } @else {
        <button
          type="button"
          class="btn btn-secondary"
          (click)="ask(service, score)"
          [disabled]="busy() || !brief.trim()"
        >
          Send this selection
        </button>
      }
      @if (review(); as result) {
        @if (result.revision === revision() && selectionKey() === key(result.selection)) {
          <p class="font-semibold mt-3">Proposed additions</p>
          @for (n of result.notes; track $index) {
            <p>
              Bar {{ n.bar }} · step {{ n.step }} · MIDI {{ n.pitch }} × {{ n.length }} · velocity
              {{ n.velocity }}
            </p>
          }
          <p>{{ result.credit }}</p>
          <button type="button" class="btn btn-primary" (click)="apply(result)">
            Accept notes and credit
          </button>
          <button type="button" class="btn btn-secondary" (click)="review.set(null)">Reject</button>
        } @else {
          <p>The selection changed. Request a new suggestion.</p>
        }
      }
    } @else {
      <p>
        {{
          busy()
            ? 'Checking availability…'
            : 'Suggestions are unavailable. You can still edit the score.'
        }}
      </p>
    }
    @if (error()) {
      <p role="alert" class="text-danger-fg">{{ error() }}</p>
    }`,
})
export class NoteSuggestions extends SelectionSuggestions {
  readonly editor = input.required<SoundEditor>();
  protected readonly action = 'notes';
  protected readonly review = signal<Review | null>(null);
  protected brief = '';
  protected key(score: SoundSelection) {
    return JSON.stringify(score);
  }
  protected selectionKey() {
    return this.key(this.editor().selection());
  }
  protected available(score: SoundSelection) {
    const count = score.lastBar - score.firstBar + 1;
    return count > score.lockedBars.length && count <= 8 && score.notes.length <= 96;
  }
  protected async ask(service: Offer, score: SoundSelection) {
    if (!this.available(score) || this.busy()) return;
    this.busy.set(true);
    this.review.set(null);
    this.error.set('');
    const revision = this.revision();
    try {
      const result = await this.propose<Proposal>(
        service,
        'track',
        this.brief,
        this.key(score),
        revision,
        { score }
      );
      if (result)
        this.review.set({
          revision,
          selection: score,
          notes: result.notes,
          credit: 'Note suggestions · ' + service.provider,
        });
      else this.error.set('The score changed. Review the selection again.');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected apply(result: Review) {
    if (this.revision() !== result.revision || this.key(result.selection) !== this.selectionKey())
      return;
    try {
      this.editor().acceptNotes(result.selection, result.notes, result.credit);
      this.review.set(null);
    } catch {
      this.error.set('These notes conflict with the current score. Choose another selection.');
    }
  }
}
