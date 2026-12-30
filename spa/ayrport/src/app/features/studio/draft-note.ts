import { Component, input, output, signal } from '@angular/core';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import type { DraftAutosave } from './draft-autosave';

/** Says where the draft is, and offers what can be done about it. */
@Component({
  selector: 'app-draft-note',
  imports: [ConfirmDialogComponent],
  template: `
    @if (draft().state() === 'conflict') {
      <div
        class="notice notice-warning flex-col items-start"
        role="alert"
        data-testid="draft-conflict"
      >
        <p>
          This draft was changed somewhere else, in another tab or by somebody in your workspace.
          What you write here isn’t saved until you choose.
        </p>
        <div class="flex flex-wrap gap-2">
          <button type="button" class="btn btn-secondary min-h-11" (click)="other.emit()">
            Open the other draft
          </button>
          <button type="button" class="btn btn-ghost min-h-11" (click)="draft().keepMine()">
            Keep what is here
          </button>
        </div>
      </div>
    } @else {
      <div class="flex flex-wrap items-center gap-x-4 gap-y-1 text-sm">
        @if (written() && draft().state() === 'failed') {
          <p class="text-warning-fg" role="alert" data-testid="draft-state">
            The draft isn’t saved. {{ draft().problem() }} It is tried again by itself.
          </p>
        } @else {
          <p class="text-fg-2" data-testid="draft-state">
            {{
              !written()
                ? same()
                : draft().state() === 'saving'
                  ? 'Saving the draft…'
                  : 'Your draft is saved in the workspace.'
            }}
          </p>
        }
        @if (written()) {
          <button type="button" class="link" (click)="discarding.set(true)">
            Discard the draft
          </button>
        }
      </div>
    }
    @if (newer() && written()) {
      <div class="notice notice-info mt-4 flex-col items-start" data-testid="newer-version">
        <p>There is a newer version than the one this draft started from.</p>
        <div class="flex flex-wrap gap-2">
          <button type="button" class="btn btn-secondary min-h-11" (click)="discarding.set(true)">
            Open it instead of the draft
          </button>
          <button type="button" class="btn btn-ghost min-h-11" (click)="kept.emit()">
            Keep the draft
          </button>
        </div>
      </div>
    }
    @if (discarding()) {
      <app-confirm-dialog
        title="Discard the draft?"
        [message]="
          'What no version has is gone for good. ' +
          (saved() ? 'The newest version opens in its place.' : 'You start again from nothing.')
        "
        confirmLabel="Discard it"
        (confirmed)="discarding.set(false); discarded.emit()"
        (cancelled)="discarding.set(false)"
      />
    }
  `,
})
export class DraftNoteComponent {
  readonly draft = input.required<DraftAutosave>();
  /** There is something that no version has. */
  readonly written = input.required<boolean>();
  /** The title has a version. */
  readonly saved = input.required<boolean>();
  /** Somebody saved a version after this draft was started. */
  readonly newer = input(false);
  /** What it says when everything is in a version. */
  readonly same = input('');
  readonly other = output();
  readonly kept = output();
  readonly discarded = output();
  protected readonly discarding = signal(false);
}
