import { HttpClient } from '@angular/common/http';
import { Component, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import type { GameCard } from './game-card';

/** Asks before a title with mature themes opens, with its publisher's notes. The answer lasts for the browser session. */
@Component({
  selector: 'app-content-notice',
  host: { class: 'block' },
  imports: [RouterLink],
  template: `
    @let story = card().kind === 'story';
    <div class="max-w-xl" [class.card]="!inFeed()">
      <p class="eyebrow mb-3" i18n>Mature themes</p>
      <p class="section-title" role="heading" [attr.aria-level]="level()">
        @if (story) {
          <ng-container i18n>Before you read</ng-container>
        } @else {
          <ng-container i18n>Before you open</ng-container>
        }
      </p>
      <p class="mt-3 text-base whitespace-pre-line">{{ card().contentNotes }}</p>
      @if (problem()) {
        <p class="mt-3 text-sm text-danger-fg" role="alert">{{ problem() }}</p>
      }
      <div class="mt-6 flex flex-wrap gap-3">
        <button
          type="button"
          class="btn btn-primary min-h-11"
          [disabled]="busy()"
          (click)="confirm()"
        >
          @if (story) {
            <ng-container i18n>Show this story</ng-container>
          } @else {
            <ng-container i18n>Show this artifact</ng-container>
          }
        </button>
        @if (inFeed()) {
          <button
            type="button"
            class="btn btn-secondary min-h-11"
            [disabled]="busy()"
            (click)="skipped.emit()"
            i18n
          >
            Skip
          </button>
        } @else {
          <a
            class="btn btn-secondary min-h-11"
            [routerLink]="instance.listPath(story ? 'story' : 'game')"
            i18n
            >Go back</a
          >
        }
      </div>
    </div>
  `,
})
export class ContentNoticeComponent {
  private readonly http = inject(HttpClient);
  protected readonly instance = inject(Instance);
  readonly card = input.required<Pick<GameCard, 'id' | 'kind' | 'contentNotes'>>();
  readonly level = input(1);
  /** On a card of Explore, where the way on is the next card. */
  readonly inFeed = input(false);
  readonly confirmed = output();
  readonly skipped = output();
  protected readonly busy = signal(false);
  protected readonly problem = signal('');

  protected async confirm(): Promise<void> {
    const { id, contentNotes } = this.card();
    this.busy.set(true);
    this.problem.set('');
    try {
      await firstValueFrom(
        this.http.post(
          `/api/games/${encodeURIComponent(id)}/acknowledge`,
          { contentNotes },
          inlineErrors()
        )
      );
      this.confirmed.emit();
    } catch {
      this.problem.set(
        $localize`Couldn’t confirm this advisory. Reload to see the latest content notes.`
      );
    } finally {
      this.busy.set(false);
    }
  }
}

/** The publisher's notes on a title's page; nothing without any. */
@Component({
  selector: 'app-content-notes',
  host: { class: 'block' },
  template: `
    @if (card().contentNotes) {
      <p class="mt-5">
        <strong>
          @if (card().suitability === 'mature') {
            <ng-container i18n>Mature themes</ng-container>
          } @else {
            <ng-container i18n>Content notes</ng-container>
          }
        </strong>
        · {{ card().contentNotes }}
      </p>
    }
  `,
})
export class ContentNotesComponent {
  readonly card = input.required<GameCard>();
}
