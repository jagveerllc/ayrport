import { Component, computed, input, output } from '@angular/core';
import {
  approvedPath,
  newId,
  publicParts,
  type EditedExcerpt,
  type EditedScene,
  type Excerpt,
} from './story';
import type { ScenePlace } from './story-scene';

/** The short samples a story offers in Explore: which scenes each one shows. */
@Component({
  selector: 'app-story-excerpts',
  template: `
    <section class="card" aria-labelledby="story-excerpts-title">
      <h2 id="story-excerpts-title" class="section-title">Excerpts for Explore</h2>
      <p class="mt-2 text-sm text-fg-2">
        A sample of up to two minutes that people meet in Explore. It shows scenes that follow each
        other without a choice. You publish each one yourself, on the story’s Excerpts tab.
      </p>
      @if (paid()) {
        <p class="mt-2 text-sm text-fg-2">
          A paid story needs at least one free excerpt. Review each scene and its complete files.
          Choices stop at the end of the sample. Keep at least one scene private. Publish the story
          first, then an excerpt to start the sales review.
        </p>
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
                      {{ scene.title || id }}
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
              @if (approved(excerpt, path.scenes, scenes())) {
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
  readonly scenes = input<EditedScene[]>([]);
  readonly paid = input(false);
  readonly changed = output<EditedExcerpt[]>();

  protected readonly byId = computed(
    () => new Map(this.scenes().map((scene) => [scene.id, scene]))
  );
  protected readonly approved = approvedPath;

  protected approve(excerpt: EditedExcerpt, ids: string[]): void {
    this.patch(excerpt, { approved: publicParts(ids, this.scenes()) });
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
