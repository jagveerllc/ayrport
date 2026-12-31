import { Component, input, output } from '@angular/core';
import { WorkStatement } from '@/features/works/work-statement';
import { WORDS, type WorkRelease } from './studio-work';

/** What a title's page says about it, which comes from the selected version's file and changes only with another version. */
@Component({
  selector: 'app-studio-statement',
  imports: [WorkStatement],
  template: `
    <section class="card" aria-labelledby="from-file" data-testid="studio-statement">
      <h2 id="from-file" class="section-title">From the file</h2>
      <p class="mt-2 text-sm text-fg-2">
        The title, the description, the credits and everything else that the {{ words.name }}’s page
        says are in the file’s <code>ayr.json</code>. To change them, change them there and make
        another version.
        @if (canMake()) {
          <button type="button" class="link" (click)="make.emit()">Open the version in Make</button>
        }
      </p>
      @if (release(); as version) {
        <h3 class="mt-5 card-title" dir="auto">{{ version.title }}</h3>
        @if (version.description) {
          <p class="mt-1 text-sm whitespace-pre-line text-fg-2" dir="auto">
            {{ version.description }}
          </p>
        }
        @if (version.file; as file) {
          <app-work-statement class="mt-6" [file]="file" />
        }
      } @else {
        <p class="mt-4 text-sm text-fg-2">There is no version yet.</p>
      }
    </section>
  `,
})
export class StudioStatementComponent {
  /** The version that is chosen: the live one, or the one that goes live. */
  readonly release = input<WorkRelease | null>();
  /** Its files can be edited here. */
  readonly canMake = input(false);
  readonly make = output();
  protected readonly words = WORDS;
}
