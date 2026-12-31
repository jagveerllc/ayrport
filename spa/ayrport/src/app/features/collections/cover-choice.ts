import { HttpClient } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, input, model, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { colorsOf } from '@/shared/titles/cover-colors';
import type { Card } from '../works/works';
import { CollectionImage } from './collection-image';
import type { Cover } from './collections';

const TYPES = ['image/png', 'image/jpeg', 'image/webp'];
const MAX_BYTES = 16 * 1024 * 1024;

/** A picture from the person's device that isn't sent yet. */
export interface NewCover {
  file: File;
  /** Shows it in this browser. */
  url: string;
  alt: string;
}

/** The cover and the color of a collection: a picture of its owner's, or of one of its titles, and colors that go with it. */
@Component({
  selector: 'app-cover-choice',
  imports: [CollectionImage, FormsModule],
  template: `
    <fieldset>
      <legend class="label" i18n>Cover</legend>
      <div
        class="drop"
        [class.over]="over()"
        (dragover)="$event.preventDefault(); over.set(true)"
        (dragleave)="over.set(false)"
        (drop)="drop($event)"
      >
        @if (cover(); as cover) {
          <app-collection-image [url]="cover.url" [alt]="cover.alt" />
        } @else {
          <p class="text-fg-3" i18n>Drop a picture here</p>
        }
      </div>
      <div class="mt-3 flex flex-wrap items-center gap-2">
        <label class="btn btn-secondary choose">
          <input type="file" class="sr-only" [accept]="types" (change)="pick($event)" />
          <ng-container i18n>Choose a picture</ng-container>
        </label>
        @if (own() || checking()) {
          <button type="button" class="btn btn-ghost" (click)="clear()" i18n>Remove picture</button>
        }
      </div>
      <p class="hint mt-2" i18n>
        PNG, JPEG or WebP, at least 320 × 180 pixels and up to 16 MiB. Wide pictures fit best.
      </p>
      @if (problem()) {
        <p class="field-error mt-2" role="alert">{{ problem() }}</p>
      }
      @if (checking() && !upload()) {
        <p class="hint mt-2" i18n>The picture that you uploaded is still being checked.</p>
      }
      @if (upload(); as upload) {
        <label class="label mt-4 block"
          ><ng-container i18n>What does it show? (optional)</ng-container>
          <input
            class="input mt-1.5 w-full font-normal"
            maxlength="250"
            [ngModel]="upload.alt"
            (ngModelChange)="this.upload.set({ file: upload.file, url: upload.url, alt: $event })"
          />
          <span class="hint mt-1.5 block font-normal" i18n
            >For people who can’t see the picture.</span
          >
        </label>
      }
      @if (pictures().length) {
        <p class="label mt-5" id="cover-works" i18n>Or take the picture of a title</p>
        <div class="works" role="group" aria-labelledby="cover-works">
          @for (work of pictures(); track work.id) {
            <button
              type="button"
              [attr.aria-pressed]="!own() && work.id === shown()"
              (click)="take(work)"
            >
              <app-collection-image [url]="work.coverUrl!" />
              <span class="sr-only" [attr.lang]="work.language">{{ work.title }}</span>
            </button>
          }
        </div>
      }
    </fieldset>
    <fieldset class="mt-8">
      <legend class="label" i18n>Color</legend>
      <div class="mt-2 flex flex-wrap items-center gap-2.5">
        @for (option of suggested(); track option) {
          <button
            type="button"
            class="swatch"
            [style.background]="option"
            [attr.aria-label]="option"
            [attr.aria-pressed]="option === color()"
            (click)="color.set(option)"
          ></button>
        }
        <label class="own-color">
          <input
            type="color"
            class="swatch"
            [value]="color() || '#2c2c2e'"
            (input)="color.set($any($event.target).value)"
          />
          <ng-container i18n>Your own</ng-container>
        </label>
        @if (color()) {
          <button type="button" class="btn btn-ghost" (click)="color.set('')" i18n>No color</button>
        }
      </div>
      <p class="hint mt-2" i18n>
        The name stands on it, in black or white, whichever is easier to read.
      </p>
    </fieldset>
  `,
  styles: `
    .drop {
      position: relative;
      display: grid;
      place-items: center;
      margin-top: 0.375rem;
      aspect-ratio: 16 / 9;
      overflow: hidden;
      border-radius: 0.875rem;
      background: var(--color-surface-2);
    }
    .drop.over {
      outline: 3px dashed var(--color-fg);
      outline-offset: 3px;
    }
    .drop > app-collection-image {
      position: absolute;
      inset: 0;
    }
    .choose:focus-within {
      outline: 2px solid var(--color-fg);
      outline-offset: 2px;
    }
    .works {
      position: relative;
      display: flex;
      gap: 0.625rem;
      margin: 0.25rem -0.25rem 0;
      padding: 0.25rem;
      overflow-x: auto;
    }
    .works button {
      flex: none;
      width: 6.5rem;
      aspect-ratio: 16 / 9;
      overflow: hidden;
      border-radius: 0.5rem;
      background: var(--color-surface-2);
    }
    .works app-collection-image {
      height: 100%;
    }
    .works [aria-pressed='true'] {
      outline: 2px solid var(--color-fg);
      outline-offset: 2px;
    }
    .own-color {
      display: inline-flex;
      align-items: center;
      gap: 0.625rem;
      font-weight: 600;
      cursor: pointer;
    }
  `,
})
export class CoverChoice {
  private readonly http = inject(HttpClient);
  /** The titles in the collection. */
  readonly works = input.required<Card[]>();
  /** The picture that the owner uploaded before, as long as they keep it. */
  readonly uploaded = model.required<Cover | null>();
  /** They uploaded one that is still being checked, and keep it too. */
  readonly checking = model.required<boolean>();
  /** One that goes up when the collection is saved. */
  readonly upload = model.required<NewCover | null>();
  /** The title whose picture they chose. */
  readonly coverId = model.required<string | null>();
  /** `#rrggbb`, empty for none. */
  readonly color = model.required<string>();
  protected readonly types = TYPES.join();
  protected readonly over = signal(false);
  protected readonly problem = signal('');
  protected readonly suggested = signal<string[]>([]);
  protected readonly own = computed(() => !!this.upload() || !!this.uploaded());
  protected readonly pictures = computed(() => this.works().filter(({ coverUrl }) => coverUrl));
  /** The title whose picture shows without one of the owner's. */
  protected readonly shown = computed(() => {
    const pictures = this.pictures();
    return (pictures.find(({ id }) => id === this.coverId()) ?? pictures[0])?.id;
  });
  protected readonly cover = computed(() => {
    const work = this.pictures().find(({ id }) => id === this.shown());
    return (
      this.upload() ??
      this.uploaded() ??
      (work ? { url: work.coverUrl!, alt: work.alt ?? '' } : null)
    );
  });
  /** The person picked a color themselves, so that a new cover leaves it alone. */
  private readonly picked = () => !!this.color() && !this.suggested().includes(this.color());
  private looked = 0;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.letGo());
  }

  /** Colors for the cover that shows now, without changing anything. */
  async look(): Promise<void> {
    const cover = this.cover();
    const looked = ++this.looked;
    if (!cover) return this.suggested.set([]);
    try {
      const picture =
        this.upload()?.file ??
        (await firstValueFrom(
          this.http.get(cover.url, { ...inlineErrors(), responseType: 'blob' })
        ));
      const colors = await colorsOf(picture);
      if (looked === this.looked) this.suggested.set(colors);
    } catch {
      if (looked === this.looked) this.suggested.set([]);
    }
  }

  protected pick(event: Event): void {
    const field = event.target as HTMLInputElement;
    this.use(field.files?.[0]);
    // The same file can be chosen again after it was removed.
    field.value = '';
  }

  protected drop(event: DragEvent): void {
    event.preventDefault();
    this.over.set(false);
    this.use(event.dataTransfer?.files[0]);
  }

  protected clear(): void {
    this.letGo();
    this.uploaded.set(null);
    this.checking.set(false);
    void this.follow();
  }

  protected take(work: Card): void {
    this.letGo();
    this.uploaded.set(null);
    this.checking.set(false);
    this.coverId.set(work.id);
    void this.follow();
  }

  private use(file: File | undefined): void {
    if (!file) return;
    this.problem.set(
      !TYPES.includes(file.type)
        ? $localize`Choose a PNG, JPEG or WebP picture.`
        : file.size > MAX_BYTES
          ? $localize`Choose a picture of up to 16 MiB.`
          : ''
    );
    if (this.problem()) return;
    this.letGo();
    this.upload.set({ file, url: URL.createObjectURL(file), alt: '' });
    void this.follow();
  }

  /** Takes the most striking color of the new cover, unless the person picked one. */
  private async follow(): Promise<void> {
    const picked = this.picked();
    await this.look();
    if (!picked) this.color.set(this.suggested()[0] ?? '');
  }

  private letGo(): void {
    const upload = this.upload();
    if (upload) URL.revokeObjectURL(upload.url);
    this.upload.set(null);
    this.problem.set('');
  }
}
