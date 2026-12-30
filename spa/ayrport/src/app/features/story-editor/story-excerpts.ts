import { Component, computed, input, output } from '@angular/core';
import {
  approvedPath,
  newId,
  approveExcerpt,
  type EditedExcerpt,
  type EditedStory,
  type Excerpt,
} from './story';
import type { ScenePlace } from './story-scene';

/** The short samples a story offers in Explore: which scenes each one shows. */
@Component({
  selector: 'app-story-excerpts',
  template: `
    <section class="card" aria-labelledby="story-excerpts-title">
      <h2 id="story-excerpts-title" class="section-title">
        {{ publishingEnabled() ? 'Excerpts for Explore' : 'Free excerpts' }}
      </h2>
      <p class="mt-2 text-sm text-fg-2">
        Choose up to two minutes of scenes that follow each other without a choice.
        @if (publishingEnabled()) {
          Publish each sample in Explore from the story’s Excerpts tab.
        }
      </p>
      @if (paid()) {
        <p class="mt-2 text-sm text-fg-2">
          To save a paid version, add at least one free excerpt and approve its scenes and complete
          files. Choices stop at the end of the sample. Keep at least one scene private. Reopening
          the story or changing the sample requires a fresh approval.
          @if (publishingEnabled()) {
            Publish the story first, then an excerpt to start the sales review.
          }
        </p>
        @if (!publishingEnabled()) {
          <p class="notice notice-info mt-3" role="status">
            Excerpt publishing is turned off on this Ayrport. You can prepare and approve the
            samples for your version here. Sales require a published excerpt.
          </p>
        }
      }
      @for (excerpt of excerpts(); track excerpt.slug; let i = $index) {
        <div class="mt-4 box p-3" role="group" [attr.aria-label]="'Excerpt ' + (i + 1)">
          <label class="block text-sm font-medium text-fg" [for]="'title-' + excerpt.slug"
            >Title</label
          >
          <input
            [id]="'title-' + excerpt.slug"
            class="input mt-2"
            maxlength="80"
            autocomplete="off"
            [value]="excerpt.title"
            (input)="patch(excerpt, { title: value($event) })"
          />
          <div class="mt-3 grid gap-3 sm:grid-cols-2">
            @for (end of ends; track end.part) {
              <label class="text-sm font-medium text-fg"
                >{{ end.label }}
                <select class="select mt-2" (change)="moveEnd(excerpt, end.part, value($event))">
                  @for (place of places(); track place.id) {
                    <option [value]="place.id" [selected]="excerpt[end.part] === place.id">
                      {{ place.name }}
                    </option>
                  }
                </select>
              </label>
            }
          </div>
          @if (paid() && paths()[i]; as path) {
            @if (path.scenes.length) {
              <p class="mt-3 text-sm font-medium text-fg">
                Free scenes and files · {{ path.durationSeconds }} s
              </p>
              <ol class="mt-1 list-decimal ps-5 text-sm text-fg-2">
                @for (id of path.scenes; track id) {
                  @if (byId().get(id); as scene) {
                    <li class="break-words">
                      <strong>{{ scene.title || id }}</strong>
                      <p class="whitespace-pre-wrap" dir="auto">{{ scene.text }}</p>
                      @if (scene.description) {
                        <p dir="auto">{{ scene.description }}</p>
                      }
                      @if (scene.captions) {
                        <p class="whitespace-pre-wrap" dir="auto">{{ scene.captions }}</p>
                      }
                      @if (scene.interaction; as interaction) {
                        <p dir="auto">{{ interaction.label }} · {{ interaction.reveal }}</p>
                      }
                      @for (part of scene.hotspots; track $index) {
                        <p dir="auto">{{ $any(part)?.label }} · {{ $any(part)?.text }}</p>
                      }
                      @if (scene.image) {
                        · {{ scene.image }}
                      }
                      @if (scene.audio) {
                        · {{ scene.audio }}
                      }
                    </li>
                  }
                }
              </ol>
              @if (approved(excerpt, path.scenes, story(), files())) {
                <p class="mt-2 text-sm text-fg" role="status">Approved for this excerpt</p>
              } @else {
                <button
                  type="button"
                  class="btn btn-secondary mt-2 min-h-11"
                  (click)="approve(excerpt, path.scenes)"
                >
                  Approve free scenes and files<span class="sr-only"> for excerpt {{ i + 1 }}</span>
                </button>
              }
            }
          }
          <button type="button" class="btn btn-ghost mt-2 min-h-11" (click)="remove(excerpt)">
            Remove<span class="sr-only"> excerpt {{ i + 1 }}</span>
          </button>
        </div>
      }
      @if (excerpts().length < 20) {
        <button type="button" class="btn btn-secondary mt-4 min-h-11" (click)="add()">
          Add an excerpt
        </button>
      }
    </section>
  `,
})
export class StoryExcerptsForm {
  readonly excerpts = input.required<EditedExcerpt[]>();
  readonly places = input.required<ScenePlace[]>();
  readonly paths = input<Excerpt[]>([]);
  readonly story = input.required<EditedStory>();
  readonly files = input.required<ReadonlyMap<string, Blob>>();
  readonly paid = input(false);
  readonly publishingEnabled = input(true);
  readonly changed = output<EditedExcerpt[]>();

  protected readonly byId = computed(
    () => new Map(this.story().scenes.map((scene) => [scene.id, scene]))
  );
  protected readonly approved = approvedPath;

  protected approve(excerpt: EditedExcerpt, ids: string[]): void {
    const reviewed = approveExcerpt(excerpt, ids, this.story(), this.files());
    this.changed.emit(this.excerpts().map((other) => (other === excerpt ? reviewed : other)));
  }

  protected readonly ends = [
    { part: 'first', label: 'From' },
    { part: 'last', label: 'To the end of' },
  ] as const;

  protected value(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }

  protected patch(excerpt: EditedExcerpt, change: Partial<EditedExcerpt>): void {
    this.changed.emit(
      this.excerpts().map((other) => (other === excerpt ? { ...excerpt, ...change } : other))
    );
  }

  protected moveEnd(excerpt: EditedExcerpt, part: 'first' | 'last', scene: string): void {
    // The story goes on after the last scene. A build finds out where that is.
    this.patch(excerpt, { [part]: scene, routeId: '' });
  }

  protected add(): void {
    const first = this.places()[0].id;
    this.changed.emit([
      ...this.excerpts(),
      { slug: newId('excerpt'), title: '', first, last: first, routeId: '' },
    ]);
  }

  protected remove(excerpt: EditedExcerpt): void {
    this.changed.emit(this.excerpts().filter((other) => other !== excerpt));
  }
}
