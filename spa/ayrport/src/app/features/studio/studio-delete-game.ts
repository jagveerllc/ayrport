import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import type { PublicationKind } from '@/api/types';
import { studioKind } from './studio-game';

/** A title as somebody types it: in any case, and with the quotes and dashes of a keyboard. */
const asTyped = (title: string) =>
  title
    .trim()
    .toLowerCase()
    .replace(/\s+/g, ' ')
    .replace(/[‘’]/g, "'")
    .replace(/[“”]/g, '"')
    .replace(/[–—]/g, '-')
    .replace(/…/g, '...');

/**
 * The studio's "Delete game" card, for a workspace's Owners and Admins: the title goes offline and away for good once
 * its name is typed (`POST .../delete`). Announces `deleted`; the page leaves for the studio.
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
        This takes the {{ name() }} offline for everyone at once and removes its versions and
        pictures.
        @if (kind() === 'game' || kind() === 'story') {
          {{ kind() === 'story' ? 'Readers' : 'Players' }} keep their saves.
        }
        It can’t be undone.
      </p>
      @if (sold()) {
        <p class="mt-2 text-sm font-semibold text-fg">
          People who bought it lose access too. To let them keep it, only stop selling it.
        </p>
      }
      <label for="delete-confirm" class="mt-5 block text-sm font-medium text-fg">
        Type <strong>{{ title() }}</strong> to confirm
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
  readonly kind = input.required<PublicationKind>();
  /** It is or was for sale, so people may have bought it. */
  readonly sold = input(false);
  protected readonly name = computed(() => studioKind(this.kind()));
  /** The title's studio route, `/api/workspaces/{workspaceId}/games/{gameId}`. */
  readonly base = input.required<string>();
  readonly title = input.required<string>();
  readonly slug = input.required<string>();
  readonly deleted = output<void>();

  private readonly http = inject(HttpClient);
  protected readonly typed = signal('');
  protected readonly deleting = signal(false);
  protected readonly error = signal('');
  protected readonly confirmed = computed(() => asTyped(this.typed()) === asTyped(this.title()));

  protected async deleteGame(): Promise<void> {
    if (!this.confirmed() || this.deleting()) return;
    this.deleting.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        this.http.post<void>(`${this.base()}/delete`, { confirm: this.slug() }, inlineErrors())
      );
      this.deleted.emit();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.deleting.set(false);
    }
  }
}
