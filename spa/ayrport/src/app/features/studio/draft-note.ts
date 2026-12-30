import { Component, computed, input, output, signal } from '@angular/core';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { RouterLink } from '@angular/router';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { errorMessage } from '@jagveerllc/platform/http';
import { previewOf, type StudioGame } from './studio-game';
import type { DraftAutosave } from './draft-autosave';

/** Says where the draft is, and offers what can be done about it. */
@Component({
  selector: 'app-draft-note',
  imports: [ConfirmDialogComponent, RegionDatePipe, RouterLink],
  template: `
    @if (draft().state() === 'conflict') {
      <div
        class="notice notice-warning flex-col items-start"
        role="alert"
        data-testid="draft-conflict"
      >
        <p>
          The shared draft or saved versions changed. Autosave is paused so you can compare and copy
          your work before choosing what to keep. The live version stays the same.
        </p>
        <button
          type="button"
          class="btn btn-secondary min-h-11"
          (click)="compare()"
          [disabled]="checking()"
        >
          {{ checking() ? 'Checking…' : 'Compare changes' }}
        </button>
        @if (warning()) {
          <p role="alert">{{ warning() }}</p>
        }
        @if (comparison(); as result) {
          <div class="grid w-full gap-3 sm:grid-cols-2">
            <label
              >Local draft when compared
              <textarea
                class="textarea mt-1 w-full"
                rows="8"
                dir="auto"
                readonly
                [value]="result.mine ? describe(result.mine) : 'No local draft changes.'"
              ></textarea>
            </label>
            <label
              >Shared draft when compared
              <textarea
                class="textarea mt-1 w-full"
                rows="8"
                dir="auto"
                readonly
                [value]="describe(result.other.draft?.content)"
              ></textarea>
            </label>
          </div>
          <section class="w-full min-w-0" data-testid="compare-versions">
            <h3 class="font-semibold">Saved versions</h3>
            @if (versions().length) {
              <p class="mt-1 text-sm">
                Uploads can finish in a different order than they started. Each preview opens in a
                new tab without changing either draft.
              </p>
              <ul class="mt-2 max-h-72 overflow-y-auto">
                @for (entry of versions(); track entry.release.id) {
                  @let release = entry.release;
                  <li class="border-t border-line py-2 text-sm wrap-anywhere">
                    @if (release.version) {
                      <strong>{{ release.version }}</strong> ·
                    }
                    Created
                    <time [attr.datetime]="release.createdAt">{{
                      release.createdAt | regionDate: 'dateTime'
                    }}</time>
                    @if (release.id === result.baseReleaseId) {
                      <span> · Local draft started here</span>
                    }
                    @if (release.id === result.other.draft?.releaseId) {
                      <span> · Shared draft started here</span>
                    }
                    @if (entry.link; as link) {
                      <a
                        class="link flex min-h-11 items-center"
                        [routerLink]="link.path"
                        [queryParams]="link.query"
                        target="_blank"
                        rel="noopener"
                        >Preview version {{ release.id
                        }}<span class="sr-only"> in a new tab</span></a
                      >
                    } @else {
                      <p>Version {{ release.id }}</p>
                    }
                  </li>
                }
              </ul>
            } @else {
              <p class="text-sm">No saved versions.</p>
            }
          </section>
          <div class="flex flex-wrap gap-2">
            <button type="button" class="btn btn-secondary min-h-11" (click)="other.emit()">
              Discard local changes and reopen
            </button>
            <button type="button" class="btn btn-ghost min-h-11" (click)="replace()">
              Replace shared draft with this page
            </button>
          </div>
        }
      </div>
    } @else {
      <div class="flex flex-wrap items-center gap-x-4 gap-y-1 text-sm">
        @if (draft().state() === 'failed') {
          <p class="text-warning-fg" role="alert" data-testid="draft-state">
            The draft isn’t saved. {{ draft().problem() }} Check the issue and edit to retry.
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
    @if (newer() && written() && draft().state() !== 'conflict') {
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
  readonly game = input<StudioGame | null>(null);
  readonly workspaceSlug = input('');
  protected readonly comparison = signal<Awaited<ReturnType<DraftAutosave['compare']>> | null>(
    null
  );
  protected readonly checking = signal(false);
  protected readonly warning = signal('');
  protected readonly versions = computed(() => {
    const game = this.game();
    return (this.comparison()?.releases ?? []).map((release) => ({
      release,
      // The title may predate this comparison. Pin even the version it considered active.
      link: game
        ? previewOf({ ...game, activeReleaseId: null }, release.id, this.workspaceSlug())
        : null,
    }));
  });

  protected describe(value: unknown): string {
    if (!value) return 'No shared draft.';
    const { story, edition } = value as {
      story?: { title: string; scenes: { title: string; text: string }[] };
      edition?: { text?: string };
    };
    const text =
      story?.scenes?.map?.((scene) => [scene.title, scene.text].join('\n')).join('\n\n') ??
      edition?.text;
    return [story?.title, text, JSON.stringify(value, null, 2)].filter(Boolean).join('\n\n');
  }

  protected async compare(): Promise<void> {
    this.warning.set('');
    this.comparison.set(null);
    this.checking.set(true);
    try {
      this.comparison.set(await this.draft().compare());
    } catch (error) {
      this.warning.set(errorMessage(error));
    } finally {
      this.checking.set(false);
    }
  }

  protected replace(): void {
    const result = this.comparison();
    this.comparison.set(null);
    if (result) void this.draft().keepMine(result.other);
  }
}
