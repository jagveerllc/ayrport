import { HttpClient } from '@angular/common/http';
import { Component, ElementRef, OnDestroy, inject, input, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import type { PublicationKind, Workspace } from '@/api/types';
import { MAX_SLUG_LENGTH, SLUG_PATTERN, slugify } from '@jagveerllc/platform/ui';
import { studioKind, studioPath, type StudioTitle } from './studio-game';
import {
  StudioStoryDetailsComponent,
  metadata,
  storyEdits,
  storyError,
  storyForm,
} from './studio-story-details';

/** Starts a title: its kind, title and slug. The new draft opens in the Studio. */
@Component({
  selector: 'app-studio-draft',
  imports: [FormsModule, StudioStoryDetailsComponent],
  template: `
    <form
      id="new-game"
      class="card h-fit scroll-mt-28"
      (ngSubmit)="gameForm.valid && create()"
      #gameForm="ngForm"
    >
      <h2 class="section-title">New {{ name(kind) }} draft</h2>
      @if (kinds().length > 1) {
        <fieldset class="mt-4" [disabled]="saving()">
          <legend class="sr-only">Draft type</legend>
          <div class="flex flex-wrap gap-2">
            @for (type of kinds(); track type) {
              <button
                type="button"
                class="chip capitalize"
                [attr.aria-pressed]="kind === type"
                (click)="kind = type; error.set('')"
              >
                {{ name(type) }}
              </button>
            }
          </div>
        </fieldset>
      }
      <p class="mt-3 text-sm text-fg-2">
        Only editors of this workspace see a draft.
        {{ kinds().length > 1 ? 'The type and slug are permanent.' : 'The slug is permanent.' }}
      </p>
      <label class="mt-6 block text-sm font-medium text-fg" for="game-title">Title</label>
      <input
        #draftTitle
        id="game-title"
        name="title"
        [disabled]="saving()"
        class="mt-2 input"
        required
        maxlength="200"
        [(ngModel)]="title"
        (ngModelChange)="titleChanged()"
        [placeholder]="'Your ' + name(kind) + ' title'"
      />
      <label class="mt-5 block text-sm font-medium text-fg" for="game-slug">Slug</label>
      <input
        id="game-slug"
        name="slug"
        [disabled]="saving()"
        #slugField="ngModel"
        [attr.aria-invalid]="slugField.touched && slugField.invalid ? 'true' : null"
        [attr.aria-describedby]="
          slugField.touched && slugField.invalid ? 'slug-help slug-error' : 'slug-help'
        "
        class="mt-2 input"
        required
        [maxlength]="maxSlugLength"
        [pattern]="slugPattern"
        [(ngModel)]="slug"
        (ngModelChange)="slugEdited = true"
        [placeholder]="'your-' + name(kind)"
      />
      <p id="slug-help" class="mt-1 text-xs text-fg-3">
        Use lowercase letters and numbers with single hyphens between words, like space-race.
      </p>
      @if (slugField.touched && slugField.invalid) {
        <p id="slug-error" class="mt-1 text-sm text-danger-fg" role="alert">
          @if (!slug) {
            Enter a slug for your {{ name(kind) }}.
          } @else if (slug.includes('--')) {
            Replace consecutive hyphens with a single hyphen.
          } @else if (slug.startsWith('-') || slug.endsWith('-')) {
            Begin and end with a letter or number.
          } @else {
            Remove spaces and symbols and use lowercase letters.
          }
        </p>
      }
      <label class="mt-5 block text-sm font-medium text-fg" for="game-description"
        >Description <span class="font-normal text-fg-3">(optional)</span></label
      >
      <textarea
        id="game-description"
        name="description"
        [disabled]="saving()"
        rows="4"
        maxlength="2000"
        class="mt-2 textarea"
        [(ngModel)]="description"
        [placeholder]="
          kind === 'story'
            ? 'Introduce the story without spoilers.'
            : kind === 'game'
              ? 'What do players do in this game?'
              : 'Introduce the work.'
        "
      ></textarea>
      @if (kind === 'story') {
        <app-studio-story-details [(fields)]="story" [disabled]="saving()" [creating]="true" />
      }
      @if (error()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }
      <button
        type="submit"
        class="btn btn-primary mt-6"
        [disabled]="gameForm.invalid || saving() || invalidStory() || !title.trim()"
      >
        {{ saving() ? 'Creating…' : 'Create draft' }}
      </button>
    </form>
  `,
})
export class StudioDraftComponent implements OnDestroy {
  readonly workspace = input.required<Workspace>();
  readonly kinds = input.required<readonly PublicationKind[]>();

  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly titleField = viewChild.required<ElementRef<HTMLInputElement>>('draftTitle');
  protected readonly name = studioKind;
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected readonly maxSlugLength = MAX_SLUG_LENGTH;
  protected readonly slugPattern = SLUG_PATTERN.source;
  private chosen?: PublicationKind;
  protected get kind(): PublicationKind {
    return this.chosen ?? this.kinds()[0];
  }
  protected set kind(kind: PublicationKind) {
    this.chosen = kind;
  }
  protected title = '';
  protected slug = '';
  protected slugEdited = false;
  protected description = '';
  protected story = storyForm();
  private created = false;
  private destroyed = false;

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  hasEdits(): boolean {
    return (
      !this.created &&
      !!(
        this.title ||
        this.slug ||
        this.description ||
        Object.keys(storyEdits(this.story, null)).length
      )
    );
  }

  focus(): void {
    this.titleField().nativeElement.focus();
  }

  protected invalidStory(): boolean {
    return this.kind === 'story' && !!storyError(this.story);
  }

  protected titleChanged(): void {
    if (!this.slugEdited) this.slug = slugify(this.title);
  }

  protected async create(): Promise<void> {
    if (this.saving() || this.invalidStory() || !this.title.trim()) return;
    const workspace = this.workspace();
    this.saving.set(true);
    this.error.set('');
    try {
      const title = await firstValueFrom(
        this.http.post<StudioTitle>(
          `/api/workspaces/${encodeURIComponent(workspace.id)}/games`,
          {
            slug: this.slug.trim(),
            title: this.title.trim(),
            description: this.description.trim(),
            ...(this.kind === 'game' ? {} : { kind: this.kind }),
            ...(this.kind === 'story' ? { story: metadata(this.story) } : {}),
          },
          inlineErrors()
        )
      );
      if (this.destroyed) return;
      this.created = true;
      await this.router.navigate(studioPath(workspace.slug, title));
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
