import { Component, computed, input, model } from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { PublicationKind, WorkMetadata } from '@/api/types';

/** Who made a title and how, as its form has it: the accessibility features are lines of text. */
export type WorkForm = Omit<WorkMetadata, 'accessibility'> & { accessibility: string };

export const workForm = (work?: WorkMetadata | null): WorkForm => ({
  author: work?.author ?? '',
  language: work?.language ?? 'en',
  minutes: work?.minutes ?? 0,
  narrated: work?.narrated ?? false,
  credits: work?.credits ?? '',
  license: work?.license ?? '',
  process: work?.process ?? '',
  accessibility: work?.accessibility.join('\n') ?? '',
});

export const workBody = (form: WorkForm): WorkMetadata => ({
  ...form,
  author: form.author.trim(),
  language: form.language.trim(),
  credits: form.credits.trim(),
  license: form.license.trim(),
  process: form.process.trim(),
  accessibility: form.accessibility
    .split('\n')
    .map((feature) => feature.trim())
    .filter(Boolean),
});

/** Why these can't be saved, or nothing. */
export function workIssue(form: WorkForm, kind: PublicationKind): string {
  const { author, language, minutes, accessibility } = workBody(form);
  if (!author) return 'Enter the byline.';
  if (!/^[a-z]{2,8}(-[a-z0-9]{1,8})*$/i.test(language))
    return 'Enter a language code such as en, es or pt-BR.';
  if (kind === 'story' && !(Number.isInteger(minutes) && minutes >= 1 && minutes <= 1440))
    return 'Enter how long it takes to read, in whole minutes from 1 to 1,440.';
  if (accessibility.length > 12 || accessibility.some((feature) => feature.length > 60))
    return 'Use up to 12 accessibility features, each up to 60 characters.';
  return new Set(accessibility.map((feature) => feature.toLowerCase())).size < accessibility.length
    ? 'List each accessibility feature once.'
    : '';
}

/** The fields that differ from what is saved. */
export function workEdits(form: WorkForm, base?: WorkMetadata | null): Partial<WorkForm> {
  const before = workForm(base);
  return Object.fromEntries(
    Object.entries(form).filter(([field, value]) => value !== before[field as keyof WorkForm])
  );
}

/** The byline and language of a title, or with `more` its credits, license, making and accessibility. */
@Component({
  selector: 'app-studio-work-details',
  imports: [FormsModule],
  host: { class: 'block' },
  template: `
    <fieldset class="grid min-w-0 gap-5" [disabled]="disabled()">
      @if (!more()) {
        <legend class="sr-only">Byline and language</legend>
        <div>
          <label class="block text-sm font-medium text-fg" for="byline">Byline</label>
          <input
            class="input mt-2"
            id="byline"
            maxlength="160"
            required
            placeholder="Your name, a pen name or a team"
            [ngModelOptions]="alone"
            [ngModel]="fields().author"
            (ngModelChange)="patch({ author: $event })"
          />
        </div>
        <div class="grid grid-cols-2 gap-3">
          <label class="text-sm font-medium text-fg"
            >Language
            <input
              class="input mt-2"
              id="language"
              placeholder="en"
              maxlength="35"
              required
              [ngModelOptions]="alone"
              [ngModel]="fields().language"
              (ngModelChange)="patch({ language: $event })"
            />
          </label>
          @if (story()) {
            <label class="text-sm font-medium text-fg"
              >Minutes to read
              <input
                class="input mt-2"
                id="minutes"
                type="number"
                required
                min="1"
                max="1440"
                step="1"
                [ngModelOptions]="alone"
                [ngModel]="fields().minutes"
                (ngModelChange)="patch({ minutes: $event })"
              />
            </label>
          }
        </div>
        @if (story()) {
          <label class="flex min-h-11 items-center gap-2 text-sm text-fg-2">
            <input
              type="checkbox"
              class="checkbox"
              [ngModelOptions]="alone"
              [ngModel]="fields().narrated"
              (ngModelChange)="patch({ narrated: $event })"
            />
            Somebody reads it aloud
          </label>
        }
      } @else {
        <legend class="sr-only">Credits and how it was made</legend>
        <label class="block text-sm font-medium text-fg"
          >Credits
          <textarea
            class="textarea mt-2"
            rows="2"
            maxlength="2000"
            id="credits"
            placeholder="Illustrations, narration, music and sources"
            [ngModelOptions]="alone"
            [ngModel]="fields().credits"
            (ngModelChange)="patch({ credits: $event })"
          ></textarea>
        </label>
        @if (!restricted()) {
          <label class="block text-sm font-medium text-fg"
            >License
            <input
              class="input mt-2"
              id="license"
              maxlength="250"
              placeholder="CC BY 4.0"
              [ngModelOptions]="alone"
              [ngModel]="fields().license"
              (ngModelChange)="patch({ license: $event })"
            />
          </label>
        }
        <label class="block text-sm font-medium text-fg"
          >How it was made
          <textarea
            class="textarea mt-2"
            rows="3"
            maxlength="4000"
            id="process"
            placeholder="Tools, models or methods you want to share"
            [ngModelOptions]="alone"
            [ngModel]="fields().process"
            (ngModelChange)="patch({ process: $event })"
          ></textarea>
        </label>
        <label class="block text-sm font-medium text-fg"
          >Accessibility features
          <textarea
            class="textarea mt-2"
            rows="3"
            id="accessibility"
            placeholder="Reduced motion"
            aria-describedby="accessibility-help"
            [ngModelOptions]="alone"
            [ngModel]="fields().accessibility"
            (ngModelChange)="patch({ accessibility: $event })"
          ></textarea>
        </label>
        <p id="accessibility-help" class="-mt-4 text-xs text-fg-3">
          One per line, up to 12. Only list features you have tested.
        </p>
      }
    </fieldset>
  `,
})
export class StudioWorkDetailsComponent {
  readonly kind = input.required<PublicationKind>();
  readonly fields = model.required<WorkForm>();
  readonly more = input(false);
  readonly restricted = input(false);
  readonly disabled = input(false);
  protected readonly alone = { standalone: true };
  protected readonly story = computed(() => this.kind() === 'story');
  protected patch(change: Partial<WorkForm>): void {
    this.fields.update((fields) => ({ ...fields, ...change }));
  }
}
