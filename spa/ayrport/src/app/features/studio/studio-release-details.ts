import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import type { PublicationKind } from '@/api/types';
import { WORDS } from './studio-game';

/** A validated release as the studio lists it (`GET .../releases`). */
export interface GameRelease {
  id: string;
  createdAt: string;
  sha256: string;
  artifact?: {
    action: string;
    categories: string[];
    previews: { slug: string; mode: string; title: string; durationSeconds: number }[];
  } | null;
  /** The publisher's version label, such as "1.2.0". */
  version?: string | null;
  /** What changed, plain text with line breaks. */
  notes?: string | null;
}

export const MAX_RELEASE_VERSION = 40;
export const MAX_RELEASE_NOTES = 2000;

/**
 * A release's notes in the studio's release list, and the form that sets its version label and notes
 * (`PATCH .../releases/{id}`). Players see both fields as plain text with the active release.
 */
@Component({
  selector: 'app-studio-release-details',
  template: `
    <div class="mt-3" data-testid="release-details">
      @if (!editing()) {
        @if (release().notes) {
          <p
            class="whitespace-pre-line break-words text-sm text-fg-2"
            data-testid="release-notes"
            [textContent]="release().notes"
          ></p>
        }
        @if (canEdit()) {
          <button
            type="button"
            class="mt-2 text-xs font-medium text-accent-fg"
            data-testid="edit-release-details"
            (click)="edit()"
          >
            {{
              release().version || release().notes
                ? 'Edit number and notes'
                : 'Add a number and notes'
            }}
          </button>
        }
      } @else {
        <label [for]="'release-version-' + release().id" class="block text-xs font-medium text-fg"
          >Version number</label
        >
        <input
          [id]="'release-version-' + release().id"
          class="input mt-1"
          autocomplete="off"
          placeholder="1.2.0"
          [maxLength]="maxVersion"
          [value]="version()"
          [disabled]="saving()"
          (input)="version.set($any($event.target).value)"
        />
        <label
          [for]="'release-notes-' + release().id"
          class="mt-3 block text-xs font-medium text-fg"
          >What’s new</label
        >
        <textarea
          [id]="'release-notes-' + release().id"
          class="textarea mt-1"
          rows="4"
          [maxLength]="maxNotes"
          [value]="notes()"
          [disabled]="saving()"
          (input)="notes.set($any($event.target).value)"
        ></textarea>
        <p class="mt-1 text-xs text-fg-3">
          {{ words().people }} see both on the {{ words().name }}’s page while this version is live.
        </p>
        @if (error()) {
          <p class="mt-2 text-sm text-danger-fg" role="alert">{{ error() }}</p>
        }
        <div class="mt-3 flex flex-wrap gap-3">
          <button
            type="button"
            class="btn btn-primary btn-sm"
            [disabled]="saving()"
            (click)="save()"
          >
            {{ saving() ? 'Saving…' : 'Save' }}
          </button>
          <button
            type="button"
            class="btn btn-secondary btn-sm"
            [disabled]="saving()"
            (click)="cancel()"
          >
            Cancel
          </button>
        </div>
      }
    </div>
  `,
})
export class StudioReleaseDetailsComponent {
  readonly kind = input<PublicationKind>('game');
  /** The game's studio route, `/api/workspaces/{workspaceId}/games/{gameId}`. */
  readonly base = input.required<string>();
  readonly release = input.required<GameRelease>();
  /** The workspace may publish now and the game isn't suspended. */
  readonly canEdit = input(false);
  /** The release as saved. */
  readonly saved = output<GameRelease>();

  private readonly http = inject(HttpClient);
  protected readonly words = computed(() => WORDS[this.kind()]);
  protected readonly maxVersion = MAX_RELEASE_VERSION;
  protected readonly maxNotes = MAX_RELEASE_NOTES;
  protected readonly editing = signal(false);
  protected readonly saving = signal(false);
  protected readonly version = signal('');
  protected readonly notes = signal('');
  protected readonly error = signal('');

  hasEdits(): boolean {
    return (
      this.editing() &&
      (this.version() !== (this.release().version ?? '') ||
        this.notes() !== (this.release().notes ?? ''))
    );
  }

  protected edit(): void {
    this.version.set(this.release().version ?? '');
    this.notes.set(this.release().notes ?? '');
    this.error.set('');
    this.editing.set(true);
  }

  protected cancel(): void {
    this.editing.set(false);
    this.error.set('');
  }

  protected async save(): Promise<void> {
    if (this.saving()) return;
    this.saving.set(true);
    this.error.set('');
    try {
      const release = await firstValueFrom(
        this.http.patch<GameRelease>(
          `${this.base()}/releases/${encodeURIComponent(this.release().id)}`,
          { version: this.version(), notes: this.notes() },
          inlineErrors()
        )
      );
      this.editing.set(false);
      this.saved.emit(release);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
