import { HttpClient } from '@angular/common/http';
import { Component, ElementRef, OnDestroy, inject, input, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import type { PublicationKind, Workspace } from '@/api/types';
import { studioKind, studioPath, type StudioTitle } from './studio-game';

/** Starts a title: its kind and its name. The rest is on the page of the new draft, which opens in the Studio. */
@Component({
  selector: 'app-studio-draft',
  imports: [FormsModule],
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
        A name is enough to start. Only editors of this workspace see a draft.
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
        [placeholder]="'Your ' + name(kind) + ' title'"
      />
      @if (error()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }
      <button
        type="submit"
        class="btn btn-primary mt-6"
        [disabled]="gameForm.invalid || saving() || !title.trim()"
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
  private chosen?: PublicationKind;
  protected get kind(): PublicationKind {
    return this.chosen ?? this.kinds()[0];
  }
  protected set kind(kind: PublicationKind) {
    this.chosen = kind;
  }
  protected title = '';
  private created = false;
  private destroyed = false;

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  hasEdits(): boolean {
    return !this.created && !!this.title;
  }

  focus(): void {
    this.titleField().nativeElement.focus();
  }

  protected async create(): Promise<void> {
    if (this.saving() || !this.title.trim()) return;
    const workspace = this.workspace();
    this.saving.set(true);
    this.error.set('');
    try {
      const title = await firstValueFrom(
        this.http.post<StudioTitle>(
          `/api/workspaces/${encodeURIComponent(workspace.id)}/games`,
          { title: this.title.trim(), kind: this.kind },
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
