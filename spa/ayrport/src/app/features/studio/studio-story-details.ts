import { Component, computed, input, model } from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { StoryMetadata } from '@/api/types';

type StoryForm = Omit<StoryMetadata, 'accessibility'> & { accessibility: string };

export function storyForm(story?: StoryMetadata | null): StoryForm {
  return story
    ? { ...story, accessibility: story.accessibility.join('\n') }
    : {
        author: '',
        language: 'en',
        minutes: 5,
        credits: '',
        narrated: false,
        accessibility: '',
      };
}

export function metadata(fields: StoryForm): StoryMetadata {
  return {
    ...fields,
    author: fields.author.trim(),
    language: fields.language.trim(),
    credits: fields.credits.trim(),
    accessibility: fields.accessibility
      .split('\n')
      .map((label) => label.trim())
      .filter(Boolean),
  };
}

export function storyError(fields: StoryForm): string {
  const story = metadata(fields);
  if (!story.author || story.author.length > 160) return 'Enter the author or creative team.';
  if (!/^[a-z]{2,8}(-[a-z0-9]{1,8})*$/i.test(story.language) || story.language.length > 35)
    return 'Enter a language code such as en, es or pt-BR.';
  if (!Number.isInteger(story.minutes) || story.minutes < 1 || story.minutes > 1440)
    return 'Use whole minutes from 1 to 1,440.';
  if (story.accessibility.length > 12 || story.accessibility.some((label) => label.length > 60))
    return 'Use up to 12 accessibility features, each up to 60 characters.';
  if (
    new Set(story.accessibility.map((label) => label.toLowerCase())).size !==
    story.accessibility.length
  )
    return 'List each accessibility feature once.';
  return '';
}

// Only reapply the fields actually edited when resolving a concurrent listing change.
export function storyEdits(
  fields: StoryForm,
  base: StoryMetadata | null | undefined
): Partial<StoryForm> {
  const original = storyForm(base);
  return Object.fromEntries(
    (Object.keys(fields) as (keyof StoryForm)[])
      .filter((key) => fields[key] !== original[key])
      .map((key) => [key, fields[key]])
  );
}

@Component({
  selector: 'app-studio-story-details',
  imports: [FormsModule],
  template: `
    <fieldset class="mt-6 space-y-4 border-t border-line pt-4" [disabled]="disabled()">
      <legend class="pr-3 text-sm font-semibold text-fg">Story information</legend>
      <div>
        <label class="block text-sm font-medium text-fg" for="story-author"
          >Author or creative team</label
        >
        <input
          class="input mt-2"
          id="story-author"
          maxlength="160"
          required
          [ngModelOptions]="{ standalone: true }"
          [ngModel]="fields().author"
          (ngModelChange)="patch({ author: $event })"
        />
      </div>
      @if (creating()) {
        <p class="text-xs text-fg-3">
          Once the draft exists you can write the story here. Or build it on your computer with the
          <a class="link" href="/sdk/ayrport-stories.zip" download>Story tools</a>:
          <code class="wrap-anywhere"
            >python3 sdk/stories/story.py init my-story --format illustrated-story</code
          >. Your own HTML, JavaScript and SVG build works too.
        </p>
      }
      <div class="grid grid-cols-2 gap-3 text-sm">
        <label
          >Language code
          <input
            class="input mt-2"
            id="story-language"
            placeholder="en"
            maxlength="35"
            required
            [ngModelOptions]="{ standalone: true }"
            [ngModel]="fields().language"
            (ngModelChange)="patch({ language: $event })"
          />
        </label>
        <label
          >Minutes to read
          <input
            class="input mt-2"
            id="story-minutes"
            type="number"
            required
            min="1"
            max="1440"
            step="1"
            [ngModelOptions]="{ standalone: true }"
            [ngModel]="fields().minutes"
            (ngModelChange)="patch({ minutes: $event })"
          />
        </label>
      </div>
      <label class="flex min-h-11 items-center gap-2 text-sm">
        <input
          type="checkbox"
          class="checkbox"
          [ngModelOptions]="{ standalone: true }"
          [ngModel]="fields().narrated"
          (ngModelChange)="patch({ narrated: $event })"
        />
        Narrated
      </label>
      <label class="block text-sm"
        >Credits
        <textarea
          class="textarea mt-2"
          rows="2"
          maxlength="2000"
          id="story-credits"
          placeholder="Illustrations, narration, music and sources"
          [ngModelOptions]="{ standalone: true }"
          [ngModel]="fields().credits"
          (ngModelChange)="patch({ credits: $event })"
        ></textarea>
      </label>
      <label class="block text-sm"
        >Accessibility features
        <span class="mt-1 block text-xs text-fg-3"
          >One per line, up to 12. Only list features you have tested.</span
        >
        <textarea
          class="textarea mt-2"
          rows="3"
          id="story-access"
          placeholder="Reduced motion"
          [ngModelOptions]="{ standalone: true }"
          [ngModel]="fields().accessibility"
          (ngModelChange)="patch({ accessibility: $event })"
        ></textarea>
      </label>
      @if (error()) {
        <p class="text-sm text-warning-fg" role="status">{{ error() }}</p>
      }
    </fieldset>
  `,
})
export class StudioStoryDetailsComponent {
  readonly fields = model.required<StoryForm>();
  readonly disabled = input(false);
  readonly creating = input(false);
  protected readonly error = computed(() => storyError(this.fields()));
  protected patch(change: Partial<StoryForm>): void {
    this.fields.update((fields) => ({ ...fields, ...change }));
  }
}
