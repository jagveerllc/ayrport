import { Component, computed, inject, input, output } from '@angular/core';
import { Instance } from '@/core/instance';
import { NarrationEditor, type NarrationFile } from './narration-editor';
import type { WritingEditor } from '@/features/studio/writing';
import { StudioInspector } from '@/features/studio/studio-inspector';
import {
  END,
  FOLLOWING,
  TOOL_PARTS,
  newId,
  revisedScene,
  type Choice,
  type EditedScene,
} from './story';

export interface ScenePlace {
  id: string;
  name: string;
}

export interface PickedFile {
  part: 'image' | 'audio';
  file: File;
}

const NEW_SCENE = '+';
const CHOICES = '?';

const chosenFile = (event: Event): File | null => {
  const field = event.target as HTMLInputElement;
  const file = field.files?.[0] ?? null;
  // Choosing the same file again has to count as a change.
  field.value = '';
  return file;
};

/** The form of one scene: its text, picture and sound, and what comes after it. */
@Component({
  selector: 'app-story-scene',
  imports: [StudioInspector, NarrationEditor],
  template: `
    <label class="block text-sm font-medium text-fg" for="scene-title">Scene title</label>
    <input
      id="scene-title"
      class="input mt-2"
      maxlength="100"
      autocomplete="off"
      [value]="scene().title"
      (input)="patch({ title: value($event) })"
    />

    <label class="mt-5 block text-sm font-medium text-fg" for="scene-text">Text</label>
    <textarea
      #sceneText
      id="scene-text"
      class="textarea mt-2"
      rows="10"
      aria-describedby="scene-text-help"
      [value]="scene().text"
      (input)="writeText(value($event))"
    ></textarea>
    <p id="scene-text-help" class="mt-1 text-xs text-fg-3">
      Leave an empty line between paragraphs.
    </p>

    @if (authoring) {
      <app-studio-inspector
        class="mt-3 block"
        [field]="sceneText"
        [editor]="writing()"
        [label]="scene().title || 'Scene'"
      />
    }

    <fieldset class="mt-6 border-t border-line pt-4">
      <legend class="pr-3 text-sm font-semibold text-fg">Picture</legend>
      @if (scene().image) {
        <div class="flex flex-wrap items-start gap-4">
          @if (picture(); as url) {
            <img
              class="max-h-48 max-w-full rounded-md border border-line object-contain"
              [src]="url"
              [alt]="scene().description"
              data-testid="scene-picture"
            />
          }
          <button
            type="button"
            class="btn btn-ghost min-h-11"
            (click)="patch({ image: undefined, artSources: undefined, motion: undefined })"
          >
            Remove the picture
          </button>
        </div>
      }
      <label class="mt-3 block text-sm font-medium text-fg" for="scene-image">{{
        scene().image ? 'Use another picture' : 'Add a picture'
      }}</label>
      <input
        id="scene-image"
        type="file"
        accept=".png,.jpg,.jpeg,.webp,.svg,image/png,image/jpeg,image/webp,image/svg+xml"
        class="mt-2 block w-full text-sm text-fg-2 file:mr-4 file:rounded-full file:border-0 file:bg-surface-2 file:px-4 file:py-2 file:text-fg"
        (change)="pick('image', $event)"
      />
      @if (scene().image) {
        <label class="mt-4 block text-sm font-medium text-fg" for="scene-description"
          >What the picture shows</label
        >
        <textarea
          id="scene-description"
          class="textarea mt-2"
          rows="2"
          maxlength="4000"
          aria-describedby="scene-description-help"
          [value]="scene().description"
          (input)="patch({ description: value($event) })"
        ></textarea>
        <p id="scene-description-help" class="mt-1 text-xs text-fg-3">
          For readers who can’t see it.
        </p>
        <label class="mt-4 block text-sm font-medium text-fg" for="scene-motion">Movement</label>
        <select
          id="scene-motion"
          class="select mt-2 max-w-xs"
          (change)="patch({ motion: $any(value($event)) })"
        >
          @for (motion of motions; track motion[0]) {
            <option [value]="motion[0]" [selected]="motion[0] === (scene().motion ?? 'none')">
              {{ motion[1] }}
            </option>
          }
        </select>
      }
    </fieldset>

    <fieldset class="mt-6 border-t border-line pt-4">
      <legend class="pr-3 text-sm font-semibold text-fg">Sound</legend>
      @if (scene().audio) {
        <div class="flex flex-wrap items-center gap-4">
          @if (sound(); as url) {
            <audio class="max-w-full" controls [src]="url" aria-label="This scene’s sound"></audio>
          }
          <button
            type="button"
            class="btn btn-ghost min-h-11"
            (click)="
              patch({
                audio: undefined,
                captions: '',
                narration: undefined,
                paragraphCueSeconds: undefined,
              })
            "
          >
            Remove the sound
          </button>
        </div>
      } @else if (!enabled && scene().narration) {
        <p class="text-sm text-fg-2">
          Narration tools are turned off. Remove the unfinished takes to publish without them.
        </p>
        <button
          type="button"
          class="btn btn-ghost min-h-11"
          (click)="patch({ narration: undefined })"
        >
          Remove narration takes
        </button>
      }
      <label class="mt-3 block text-sm font-medium text-fg" for="scene-audio">{{
        scene().audio ? 'Use another MP3' : 'Add an MP3, such as someone reading the text'
      }}</label>
      <input
        id="scene-audio"
        type="file"
        accept=".mp3,audio/mpeg"
        class="mt-2 block w-full text-sm text-fg-2 file:mr-4 file:rounded-full file:border-0 file:bg-surface-2 file:px-4 file:py-2 file:text-fg"
        (change)="pick('audio', $event)"
      />
      @if (enabled) {
        @for (id of [scene().id]; track id) {
          <app-narration-editor
            [scene]="scene()"
            [base]="base()"
            [files]="files()"
            (changed)="patch($event)"
            (attached)="narrated.emit($event)"
          />
        }
      }
      @if ((authoring && scene().audio) || scene().paragraphCueSeconds) {
        <details class="mt-3">
          <summary class="cursor-pointer py-2 text-sm font-semibold">
            Transcript and paragraph cues
          </summary>
          <p class="text-sm text-fg-2">
            The scene text is the transcript. Start at zero, then increase each time before the
            recording ends.
          </p>
          @for (line of paragraphs(); track $index; let i = $index) {
            <label class="block mt-2 text-sm">
              <span dir="auto">{{ line }}</span>
              <span class="flex items-center gap-2">
                Paragraph {{ i + 1 }} · seconds
                <input
                  type="number"
                  min="0"
                  step="any"
                  class="input max-w-32"
                  [value]="scene().paragraphCueSeconds?.[i] ?? (i === 0 ? 0 : '')"
                  [readonly]="i === 0"
                  (change)="cue(i, $any($event.target).valueAsNumber)"
                />
              </span>
            </label>
          }
          <button type="button" class="btn btn-secondary mt-3" (click)="spreadCues()">
            Space cues evenly
          </button>
        </details>
      }
      @if (scene().audio) {
        <label class="mt-4 block text-sm font-medium text-fg" for="scene-captions"
          >Sounds beside the text <span class="font-normal text-fg-3">(optional)</span></label
        >
        <textarea
          id="scene-captions"
          class="textarea mt-2"
          rows="2"
          aria-describedby="scene-captions-help"
          [value]="scene().captions"
          (input)="patch({ captions: value($event) })"
        ></textarea>
        <p id="scene-captions-help" class="mt-1 text-xs text-fg-3">
          One per line, like “Rain on the roof”. Use “[2–4 s] Bell rings” to highlight a sound
          during playback.
        </p>
      }
    </fieldset>

    <fieldset class="mt-6 border-t border-line pt-4">
      <legend class="pr-3 text-sm font-semibold text-fg">What comes next</legend>
      <label class="block text-sm font-medium text-fg" for="scene-next">After this scene</label>
      <select id="scene-next" class="select mt-2" (change)="chooseNext(value($event))">
        @if (following(); as place) {
          <option [value]="FOLLOWING" [selected]="next() === FOLLOWING">
            Continue with {{ place.name }}
          </option>
        }
        <option [value]="END" [selected]="next() === END">The story ends</option>
        <option [value]="CHOICES" [selected]="next() === CHOICES">The reader decides</option>
        <optgroup label="Go to another scene">
          @for (place of others(); track place.id) {
            <option [value]="place.id" [selected]="next() === place.id">{{ place.name }}</option>
          }
        </optgroup>
      </select>
      @for (choice of scene().choices; track choice.id; let i = $index) {
        <div class="mt-4 box p-3" role="group" [attr.aria-label]="'Choice ' + (i + 1)">
          <label class="block text-sm font-medium text-fg" [for]="'choice-' + choice.id"
            >Choice {{ i + 1 }}</label
          >
          <input
            [id]="'choice-' + choice.id"
            class="input mt-2"
            maxlength="100"
            autocomplete="off"
            [value]="choice.label"
            (input)="patchChoice(choice, { label: value($event) })"
          />
          <label class="mt-3 block text-sm font-medium text-fg" [for]="'leads-' + choice.id"
            >Leads to</label
          >
          <select
            [id]="'leads-' + choice.id"
            class="select mt-2"
            (change)="leadTo(choice, value($event))"
          >
            <option value="" [selected]="!choice.next">Choose a scene</option>
            @for (place of others(); track place.id) {
              <option [value]="place.id" [selected]="choice.next === place.id">
                {{ place.name }}
              </option>
            }
            <option [value]="NEW_SCENE">A new scene</option>
          </select>
          @if (scene().choices.length > 2) {
            <button
              type="button"
              class="btn btn-ghost mt-2 min-h-11"
              (click)="removeChoice(choice)"
            >
              Remove<span class="sr-only"> choice {{ i + 1 }}</span>
            </button>
          }
        </div>
      }
      @if (scene().choices.length && scene().choices.length < 8) {
        <button type="button" class="btn btn-secondary mt-3 min-h-11" (click)="addChoice()">
          Add a choice
        </button>
      }
      <label class="mt-5 block text-sm font-medium text-fg" for="scene-seconds"
        >Seconds on screen</label
      >
      <input
        id="scene-seconds"
        type="number"
        min="1"
        max="3600"
        class="input mt-2 max-w-32"
        aria-describedby="scene-seconds-help"
        [value]="scene().durationSeconds"
        (input)="patch({ durationSeconds: $any($event.target).valueAsNumber })"
      />
      <p id="scene-seconds-help" class="mt-1 text-xs text-fg-3">
        For readers who let the story play by itself. It follows the length of the text until you
        change it.
      </p>
    </fieldset>

    @if (toolParts() || scene().reviewParagraphs) {
      <div class="notice notice-info mt-6 flex-col items-start" data-testid="tool-parts">
        @if (scene().reviewParagraphs) {
          <p role="alert">
            Check the sound, times and any alternative text against each paragraph before saving a
            version.
          </p>
          <ol class="list-decimal ps-5">
            @for (line of paragraphs(); track $index; let i = $index) {
              <li>
                @if (scene().paragraphCueSeconds; as cues) {
                  <strong>{{ cues[i] ?? 'Missing' }} s</strong>
                }
                <p dir="auto">{{ line }}</p>
                @for (variant of scene().variants; track $index) {
                  <p dir="auto">{{ variant.whenChoiceId }} · {{ variant.text[i] || 'Missing' }}</p>
                }
              </li>
            }
          </ol>
          <button
            type="button"
            class="btn btn-secondary min-h-11"
            (click)="patch({ reviewParagraphs: undefined })"
          >
            I checked the paragraph matches
          </button>
        } @else {
          <p>This scene also has {{ toolParts() }}.</p>
        }
        @if (toolParts()) {
          <button type="button" class="btn btn-ghost min-h-11" (click)="removeToolParts()">
            Remove them
          </button>
        }
      </div>
    }
  `,
})
export class StorySceneForm {
  protected readonly authoring = inject(Instance).authoring;
  protected readonly enabled = inject(Instance).studioMediaEnabled;
  readonly base = input('');
  readonly files = input<ReadonlyMap<string, Blob>>(new Map());
  readonly narrated = output<NarrationFile>();
  readonly writing = input<WritingEditor>();
  readonly scene = input.required<EditedScene>();
  /** Every scene in the list's order, by the name the page shows. */
  readonly places = input.required<ScenePlace[]>();
  /** Addresses of the scene's files in this page. */
  readonly picture = input<string>();
  readonly sound = input<string>();
  readonly changed = output<Partial<EditedScene>>();
  readonly picked = output<PickedFile>();
  /** A choice that has to lead to a scene which doesn't exist yet. */
  readonly sceneWanted = output<Choice>();

  protected readonly FOLLOWING = FOLLOWING;
  protected readonly END = END;
  protected readonly CHOICES = CHOICES;
  protected readonly NEW_SCENE = NEW_SCENE;
  protected readonly motions = [
    ['none', 'Still'],
    ['drift', 'Drifts slowly'],
    ['rise', 'Rises slowly'],
  ] as const;

  protected readonly following = computed((): ScenePlace | undefined => {
    const places = this.places();
    return places[places.findIndex((place) => place.id === this.scene().id) + 1];
  });
  protected readonly others = computed(() =>
    this.places().filter((place) => place.id !== this.scene().id)
  );
  protected readonly next = computed(() =>
    this.scene().choices.length ? CHOICES : this.scene().next
  );
  protected readonly paragraphs = computed(() =>
    this.scene()
      .text.split(/\n\s*\n/)
      .map((line) => line.trim())
      .filter(Boolean)
  );
  protected readonly toolParts = computed(() => {
    const parts = Object.entries(TOOL_PARTS)
      .filter(([part]) => this.scene()[part as keyof typeof TOOL_PARTS] !== undefined)
      .map(([, name]) => name);
    return new Intl.ListFormat('en').format(parts);
  });

  protected value(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }

  protected patch(change: Partial<EditedScene>): void {
    this.changed.emit(change);
  }

  protected cue(index: number, value: number) {
    const cues = this.paragraphs().map((_, i) =>
      i === 0 ? 0 : (this.scene().paragraphCueSeconds?.[i] ?? -1)
    );
    cues[index] = Number.isFinite(value) ? value : -1;
    this.patch({ paragraphCueSeconds: cues });
  }

  protected spreadCues() {
    const seconds = this.scene().narration?.mixedSeconds ?? this.scene().durationSeconds;
    this.patch({
      paragraphCueSeconds: this.paragraphs().map((_, i, lines) =>
        Number(((seconds * i) / lines.length).toFixed(5))
      ),
    });
  }

  protected writeText(text: string): void {
    const scene = this.scene();
    this.patch(revisedScene(scene, text));
  }

  protected pick(part: PickedFile['part'], event: Event): void {
    const file = chosenFile(event);
    if (file) this.picked.emit({ part, file });
  }

  protected chooseNext(next: string): void {
    if (next !== CHOICES) this.patch({ next, choices: [] });
    else this.patch({ next: END, choices: [this.blankChoice(), this.blankChoice()] });
  }

  protected addChoice(): void {
    this.patch({ choices: [...this.scene().choices, this.blankChoice()] });
  }

  protected removeChoice(choice: Choice): void {
    this.patch({ choices: this.scene().choices.filter((other) => other !== choice) });
  }

  protected patchChoice(choice: Choice, change: Partial<Choice>): void {
    this.patch({
      choices: this.scene().choices.map((other) =>
        other === choice ? { ...choice, ...change } : other
      ),
    });
  }

  protected leadTo(choice: Choice, next: string): void {
    if (next === NEW_SCENE) this.sceneWanted.emit(choice);
    else this.patchChoice(choice, { next });
  }

  protected removeToolParts(): void {
    this.patch({
      reviewParagraphs:
        this.scene().audio || this.scene().narration ? this.scene().reviewParagraphs : undefined,
      ...Object.fromEntries(Object.keys(TOOL_PARTS).map((part) => [part, undefined])),
    });
  }

  private blankChoice(): Choice {
    return { id: newId('choice'), label: '', next: '' };
  }
}
