import { Component, ElementRef, computed, input, viewChild } from '@angular/core';
import { Icon } from '@/shared/components/icon';
import { MOST_LIKE, type PictureDraft, about, money } from './asks';
import { KeptMedia } from './kept-media';
import { inWork } from './made';
import type { ProjectSession } from './project-session';

const SHAPES = [
  ['wide', 'Wide, 16:9'],
  ['tall', 'Tall, 9:16'],
  ['portrait', 'Portrait, 3:4'],
  ['square', 'Square'],
] as const;

/** Asks for a picture, or for a change to one that the work has. */
@Component({
  selector: 'app-picture-form',
  imports: [Icon, KeptMedia],
  template: `
    @let asks = session().asks;
    @let next = asks.picture();
    <form (submit)="send($event)">
      @if (asks.pictures().length) {
        <label for="picture-of" class="label">What to draw</label>
        <select
          #of
          id="picture-of"
          class="select mb-4 w-full"
          [disabled]="asks.moving()"
          (change)="set({ change: of.value || null })"
        >
          <option value="" [selected]="!next.change">A new picture</option>
          @for (file of asks.pictures(); track file.path) {
            <option [value]="file.path" [selected]="next.change === file.path">
              A change to {{ inWork(file.path) }}
            </option>
          }
        </select>
        @if (changed(); as file) {
          <app-kept-media
            class="mb-4 max-w-60"
            [path]="file.path"
            [hash]="file.sha256"
            [read]="session().read"
            alt="The picture as it is now"
          />
        }
      }
      <label for="picture-brief" class="section-title">{{
        next.change ? 'What should be different in it?' : 'What should it show?'
      }}</label>
      <textarea
        #box
        id="picture-brief"
        class="input mt-3 w-full"
        rows="3"
        maxlength="2000"
        autocomplete="off"
        [placeholder]="
          next.change
            ? 'Make it night, with a light in the window.'
            : 'A fox asleep under a street lamp while it snows.'
        "
        [disabled]="asks.moving()"
        [value]="next.brief"
        (input)="set({ brief: box.value })"
        (keydown.control.enter)="send($event)"
        (keydown.meta.enter)="send($event)"
      ></textarea>
      <div class="mt-4 grid gap-4 sm:grid-cols-2">
        @if (!next.change) {
          <div>
            <label for="picture-shape" class="label">Shape</label>
            <select
              #shape
              id="picture-shape"
              class="select w-full"
              [disabled]="asks.moving()"
              (change)="set({ shape: $any(shape.value) })"
            >
              @for (one of shapes; track one[0]) {
                <option [value]="one[0]" [selected]="next.shape === one[0]">{{ one[1] }}</option>
              }
            </select>
          </div>
        }
        @if (others().length || next.like?.length) {
          <div class="min-w-0">
            @if (others().length && next.like!.length < mostLike) {
              <label for="picture-like" class="label">Goes with</label>
              <select
                #like
                id="picture-like"
                class="select w-full"
                aria-describedby="picture-like-hint"
                [disabled]="asks.moving()"
                (change)="add(like)"
              >
                <option value="">{{ next.like?.length ? 'One more' : 'Choose a picture' }}</option>
                @for (file of others(); track file.path) {
                  <option [value]="file.path">{{ inWork(file.path) }}</option>
                }
              </select>
            } @else {
              <p class="label">Goes with</p>
            }
            @if (next.like?.length) {
              <ul class="mt-2 grid justify-items-start gap-2" aria-label="It goes with">
                @for (path of next.like; track path) {
                  <li class="box flex max-w-full items-center gap-1 pl-3 text-sm">
                    <span class="min-w-0 wrap-anywhere">{{ inWork(path) }}</span>
                    <button
                      type="button"
                      class="btn btn-ghost btn-sm"
                      [attr.aria-label]="'Leave out ' + inWork(path)"
                      [disabled]="asks.moving()"
                      (click)="leaveOut(path)"
                    >
                      <app-icon name="close" [size]="14" />
                    </button>
                  </li>
                }
              </ul>
            }
            <p id="picture-like-hint" class="mt-2 text-xs text-fg-3">
              The same people and things, drawn in the same way. Up to {{ mostLike }} pictures.
            </p>
          </div>
        }
      </div>
      <div class="mt-4 grid gap-2 text-sm">
        <label class="flex items-start gap-2">
          <input
            #clear
            type="checkbox"
            class="checkbox mt-0.5"
            [checked]="next.clear"
            [disabled]="asks.moving()"
            (change)="set({ clear: clear.checked })"
          />
          Without a background
        </label>
        @if (!next.change && !next.like?.length) {
          <label class="flex items-start gap-2">
            <input
              #styles
              type="checkbox"
              class="checkbox mt-0.5"
              [checked]="next.styles"
              [disabled]="asks.moving()"
              (change)="set({ styles: styles.checked })"
            />
            Three at once in different styles, to choose from
          </label>
        }
      </div>
      <button
        type="submit"
        class="btn btn-primary mt-4 min-h-11"
        [disabled]="disabled() || !next.brief.trim()"
      >
        {{ next.change ? 'Change it' : next.styles ? 'Draw three' : 'Draw it'
        }}{{ about(asks.picturePrice()) }}
      </button>
      <p class="mt-3 text-xs text-fg-3">
        @if (money(asks.picturePrice()?.most ?? 0); as most) {
          It never costs more than {{ most }}.
        }
        @if (next.change || next.like?.length) {
          The AI model gets your request, what this work is about and the pictures that you chose.
          Use only pictures that you may use, and nobody’s photo without asking them.
        } @else {
          The AI model gets your request and what this work is about.
        }
      </p>
    </form>
  `,
})
export class PictureForm {
  readonly session = input.required<ProjectSession>();
  readonly disabled = input(false);

  private readonly box = viewChild.required<ElementRef<HTMLTextAreaElement>>('box');
  protected readonly shapes = SHAPES;
  protected readonly mostLike = MOST_LIKE;
  protected readonly about = about;
  protected readonly money = money;
  protected readonly inWork = inWork;
  protected readonly changed = computed(() => {
    const { change } = this.session().asks.picture();
    return this.session()
      .asks.pictures()
      .find(({ path }) => path === change);
  });
  /** What else it could go with. */
  protected readonly others = computed(() => {
    const { change, like } = this.session().asks.picture();
    return this.session()
      .asks.pictures()
      .filter(({ path }) => path !== change && !like?.includes(path));
  });

  focus() {
    this.box().nativeElement.focus();
  }

  protected set(change: Partial<PictureDraft>) {
    this.session().asks.nextPicture.update((next) => ({ ...next, ...change }));
  }

  protected add(field: HTMLSelectElement) {
    const path = field.value;
    field.value = '';
    if (path) this.set({ like: [...(this.session().asks.picture().like ?? []), path] });
  }

  protected leaveOut(path: string) {
    this.set({
      like: this.session()
        .asks.picture()
        .like!.filter((one) => one !== path),
    });
    this.focus();
  }

  protected send(event: Event) {
    event.preventDefault();
    const { asks } = this.session();
    if (!this.disabled() && asks.picture().brief.trim()) void asks.draw();
  }
}
