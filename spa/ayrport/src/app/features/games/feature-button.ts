import { HttpClient } from '@angular/common/http';
import { Component, inject, input, linkedSignal, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type { GameCard } from './game-card';

/** On a title's page, for operators only: put it at the top of the list (`FeaturedTitles`), or take it out. */
@Component({
  selector: 'app-feature-button',
  host: { class: 'contents' },
  template: `
    @if (featured() !== undefined) {
      <button
        type="button"
        class="btn btn-ghost btn-sm"
        data-testid="feature"
        [disabled]="busy()"
        (click)="toggle()"
      >
        @if (featured()) {
          <ng-container i18n>Remove from the first page</ng-container>
        } @else {
          <ng-container i18n>Feature on the first page</ng-container>
        }
      </button>
    }
  `,
})
export class FeatureButton {
  private readonly http = inject(HttpClient);
  readonly card = input.required<GameCard>();
  /** Undefined for everyone but operators. */
  protected readonly featured = linkedSignal(() => this.card().featured ?? undefined);
  protected readonly busy = signal(false);

  protected async toggle(): Promise<void> {
    const featured = !this.featured();
    this.busy.set(true);
    try {
      const url = `/api/games/${this.card().id}/featured`;
      await firstValueFrom(featured ? this.http.put(url, null) : this.http.delete(url));
      this.featured.set(featured);
    } catch {
      /* The error interceptor says why. */
    } finally {
      this.busy.set(false);
    }
  }
}
