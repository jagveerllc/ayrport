import { Component, computed, input } from '@angular/core';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import type { StudioGame } from './studio-game';
import type { GameRelease } from './studio-release-details';
import type { StudioWorkComponent } from './studio-work';

export type ListingReview = Pick<
  StudioGame,
  'title' | 'description' | 'contentNotes' | 'suitability'
> & {
  paid: boolean;
  credits: string;
};

const paidParts = {
  game: ['Published gamelets are optional and stay free.', 'Full game and campaign'],
  story: [
    'A standalone excerpt is required. Publish the excerpt separately for review.',
    'Full story and its media',
  ],
  image: ['The first graphic is the free cover.', 'Remaining graphics and originals'],
  track: [
    'A shorter 5–30 second sample from this recording is required.',
    'Full recording, waveform and lyrics',
  ],
  poem: ['Only an optional shorter excerpt can be shown.', 'Full poem'],
};

/** Reflect the same release selection, listing form and blockers as the publish button. */
@Component({
  selector: 'app-publication-review',
  imports: [RegionDatePipe],
  template: ` @if (listing(); as details) {
    <details class="mt-5 rounded-xl border border-line p-3 text-sm">
      <summary class="cursor-pointer font-semibold py-1">Review listing and access</summary>
      <div class="mt-3 grid gap-x-6 gap-y-3 sm:grid-cols-2 break-words">
        <section>
          <h3 class="font-semibold">Public listing</h3>
          <p class="mt-1">{{ details.title }}</p>
          <p class="text-fg-2 whitespace-pre-wrap">{{ details.description || 'No description' }}</p>
          <p class="mt-2 capitalize">{{ details.suitability }}</p>
          @if (details.contentNotes) {
            <p>{{ details.contentNotes }}</p>
          }
          @if (details.credits) {
            <p class="mt-2 whitespace-pre-wrap">Credits · {{ details.credits }}</p>
          }
          @if (game().remixCredit; as credit) {
            <p class="mt-2">Required attribution · {{ credit }}</p>
          }
        </section>
        <section>
          <h3 class="font-semibold">Version and audience</h3>
          @if (edited()) {
            <p>New version from the current draft</p>
          } @else if (release(); as target) {
            <p>{{ target.version || (target.createdAt | regionDate: 'dateTime') }}</p>
          } @else {
            <p>No version selected</p>
          }
          <p class="mt-1">{{ access() }}</p>
          @if (details.paid) {
            <h4 class="mt-2 font-semibold">Free preview</h4>
            <p>{{ parts()[0] }}</p>
            @if (preview(); as note) {
              <p class="text-fg-2 whitespace-pre-wrap">{{ note }}</p>
            }
            <h4 class="mt-2 font-semibold">For buyers</h4>
            <p>{{ parts()[1] }}</p>
          }
        </section>
      </div>
      @if (issue()) {
        <p class="mt-3 text-danger-fg">{{ issue() }}</p>
      }
      @if (game().isPublished) {
        <p class="mt-3">
          Saving listing changes can update the live page. Publishing a version changes what opens.
        </p>
      }
    </details>
  }`,
})
export class PublicationReview {
  readonly listing = input<ListingReview>();
  readonly game = input.required<StudioGame>();
  readonly access = input.required<string>();
  readonly issue = input.required<string>();
  readonly edited = input.required<boolean>();
  readonly release = input<GameRelease | null>();
  readonly editor = input<StudioWorkComponent>();
  protected readonly parts = computed(() => paidParts[this.game().kind]);
  protected readonly preview = computed(() => {
    const editor = this.editor();
    if (!editor || (!this.edited() && editor.open() !== this.release()?.id)) return '';
    return editor.publicPreview();
  });
}
