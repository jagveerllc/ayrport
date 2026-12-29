import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';

/**
 * The studio's "Delete game" card, for a workspace's Owners and Admins: the game goes offline and away for good once
 * its slug is typed (`POST .../delete`). Announces `deleted`; the page leaves for the studio.
 */
@Component({
  selector: 'app-studio-delete-game',
  template: `
    <section
      class="card border-danger-fg/25"
      aria-labelledby="delete-game-title"
      data-testid="delete-game"
    >
      <h2 id="delete-game-title" class="section-title">Delete {{ name() }}</h2>
      <p class="mt-2 text-sm text-fg-2">
        Deleting takes the {{ name() }} offline for everyone at once and removes its releases and
        media. {{ native() ? 'Visitors' : story() ? 'Readers' : 'Players' }} keep their saves, and
        its address stays reserved. This can’t be undone.
      </p>
      @if (sold()) {
        <p class="mt-2 text-sm font-semibold text-fg">
          People who bought it lose access too. To stop selling and let them keep it, pause sales
          instead.
        </p>
      }
      <label for="delete-confirm" class="mt-5 block text-sm font-medium text-fg">
        Type <code>{{ slug() }}</code> to confirm
      </label>
      <input
        id="delete-confirm"
        class="input mt-2"
        autocomplete="off"
        spellcheck="false"
        [value]="typed()"
        (input)="typed.set($any($event.target).value)"
      />
      @if (error()) {
        <p class="mt-3 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }
      <button
        type="button"
        class="btn btn-danger mt-4"
        [disabled]="!confirmed() || deleting()"
        (click)="deleteGame()"
      >
        {{ deleting() ? 'Deleting…' : 'Delete ' + name() }}
      </button>
    </section>
  `,
})
export class StudioDeleteGameComponent {
  readonly story = input(false);
  readonly native = input(false);
  /** It is or was for sale, so people may have bought it. */
  readonly sold = input(false);
  protected readonly name = computed(() =>
    this.native() ? 'work' : this.story() ? 'story' : 'game'
  );
  /** The title's studio route, `/api/workspaces/{workspaceId}/games/{gameId}`. */
  readonly base = input.required<string>();
  readonly slug = input.required<string>();
  readonly deleted = output<void>();

  private readonly http = inject(HttpClient);
  protected readonly typed = signal('');
  protected readonly deleting = signal(false);
  protected readonly error = signal('');
  protected readonly confirmed = computed(() => this.typed().trim() === this.slug());

  protected async deleteGame(): Promise<void> {
    if (!this.confirmed() || this.deleting()) return;
    this.deleting.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        this.http.post<void>(
          `${this.base()}/delete`,
          { confirm: this.typed().trim() },
          inlineErrors()
        )
      );
      this.deleted.emit();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.deleting.set(false);
    }
  }
}
