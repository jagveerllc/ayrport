import { Component, computed, input } from '@angular/core';
import { audienceFor } from '@/core/work/words';
import type { StudioWork, WorkRelease } from './studio-work';

/** What visitors find once the chosen version is live, with what stands in its way. */
@Component({
  selector: 'app-publication-review',
  template: `
    <details
      class="mt-5 rounded-xl border border-line p-3 text-sm"
      data-testid="publication-review"
    >
      <summary class="cursor-pointer py-1 font-semibold">Review listing and access</summary>
      <div class="mt-3 grid gap-x-6 gap-y-3 wrap-anywhere sm:grid-cols-2">
        <section>
          <h3 class="font-semibold">Public listing</h3>
          @if (release(); as version) {
            <p class="mt-1" dir="auto">{{ version.title }}</p>
            <p class="whitespace-pre-line text-fg-2" dir="auto">{{ version.description }}</p>
            @if (credits(); as names) {
              <p class="mt-2">Credits · {{ names }}</p>
            }
            <p class="mt-2">{{ audienceFor(version.content.audience) }}</p>
            @for (note of version.content.notes; track $index) {
              <p dir="auto">{{ note }}</p>
            }
          } @else {
            <p class="mt-1">{{ work().title }}</p>
          }
          @if (work().remixCredit; as credit) {
            <p class="mt-2">Required attribution · {{ credit }}</p>
          }
        </section>
        <section>
          <h3 class="font-semibold">Version and audience</h3>
          <p class="mt-1">{{ release()?.version ?? 'No version selected' }}</p>
          <p class="mt-1">{{ access() }}</p>
          @if (paid()) {
            <h4 class="mt-2 font-semibold">Free preview</h4>
            <p>Published previews are always free.</p>
            <h4 class="mt-2 font-semibold">For buyers</h4>
            <p>The full artifact</p>
          }
        </section>
      </div>
      @if (issue()) {
        <p class="mt-3 text-danger-fg">{{ issue() }}</p>
      }
    </details>
  `,
})
export class PublicationReview {
  readonly work = input.required<StudioWork>();
  readonly release = input<WorkRelease | null>();
  readonly access = input.required<string>();
  /** It costs something, as the form has it. */
  readonly paid = input(false);
  readonly issue = input.required<string>();
  protected readonly audienceFor = audienceFor;
  protected readonly credits = computed(() =>
    (this.release()?.file?.creators ?? []).map(({ name }) => name).join(', ')
  );
}
