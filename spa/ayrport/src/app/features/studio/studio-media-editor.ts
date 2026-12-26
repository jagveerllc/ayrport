import { HttpClient } from '@angular/common/http';
import {
  Component,
  OnDestroy,
  OnInit,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
  viewChildren,
} from '@angular/core';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { ConfirmDialogComponent, LoadErrorComponent, ToastService } from '@jagveerllc/platform/ui';
import { poll } from '@/shared/utils/poll';
import {
  DEFAULT_MEDIA_LIMITS,
  type MediaLimits,
  type StudioMedia,
  type StudioMediaList,
  inFlight,
  processingErrorMessage,
} from './studio-media';
import { StudioMediaItemComponent } from './studio-media-item';
import { StudioMediaUploadComponent } from './studio-media-upload';

const POLL_DEADLINE_MS = 5 * 60 * 1000;

/**
 * The studio's logo and gallery editor: upload (checked and converted by the server, then polled until ready),
 * alt text and captions, gallery order and removal. Emits `changed` whenever the images players can see change,
 * since that is a new metadata revision.
 */
@Component({
  selector: 'app-studio-media-editor',
  imports: [
    LoadErrorComponent,
    ConfirmDialogComponent,
    StudioMediaItemComponent,
    StudioMediaUploadComponent,
  ],
  template: `
    <section class="card" aria-labelledby="media-title">
      <h2 id="media-title" class="section-title">
        {{ story() ? 'Cover and gallery' : 'Logo and gallery' }}
      </h2>
      <p class="mt-2 text-sm text-fg-2">
        @if (story()) {
          Place the portrait cover first in the gallery. Add a landscape illustration and two scene
          stills with descriptive text. Use spoiler-safe images suitable for everyone.
        } @else {
          Images appear on the game’s page and in the catalog. Each upload is checked and converted
          before it appears.
        }
      </p>
      @if (isPublic()) {
        <p class="mt-2 text-sm text-fg-2" data-testid="public-warning">
          Changes to a published {{ story() ? 'story' : 'game' }}’s gallery are public as soon as
          the images are ready.
        </p>
      }

      @if (loading()) {
        <p class="mt-6 text-sm text-fg-2">Loading images…</p>
      } @else if (loadError()) {
        <app-load-error class="mt-6" compact [message]="loadError()" (retry)="reload()" />
      } @else {
        @if (items().length === 0) {
          <p class="mt-6 text-sm text-fg-3">
            No images yet.
            {{
              story()
                ? 'Add a portrait illustration for the cover.'
                : 'Without a logo, players see the game’s initials.'
            }}
          </p>
        } @else {
          <ul class="mt-6 space-y-3" [attr.aria-label]="story() ? 'Story images' : 'Game images'">
            @for (item of items(); track item.id) {
              <li
                [appStudioMediaItem]="item"
                [base]="base() + '/media'"
                [limits]="limits()"
                [story]="story()"
                [canEdit]="canEdit()"
                [index]="gallery().indexOf(item)"
                [count]="gallery().length"
                [(busy)]="busy"
                (saved)="textSaved($event)"
                (failed)="actionError.set($event)"
                (moved)="move(item, $event)"
                (removing)="confirmDelete.set(item)"
              ></li>
            }
          </ul>
        }
        @if (actionError()) {
          <p class="mt-4 text-sm text-danger-fg" role="alert">{{ actionError() }}</p>
        }

        @if (canUpload()) {
          <app-studio-media-upload
            [base]="base() + '/media'"
            [items]="items()"
            [limits]="limits()"
            [story]="story()"
            [canEdit]="canEdit()"
            (uploaded)="uploaded($event)"
          />
        } @else {
          <p class="mt-6 text-sm text-fg-3">Image uploads are unavailable on this Ayrport.</p>
        }
      }
    </section>
    @if (confirmDelete(); as item) {
      <app-confirm-dialog
        title="Remove this image?"
        [message]="
          'The image “' +
          item.altText +
          '” and its stored files will be removed.' +
          (isPublic() && item.status === 'Ready'
            ? ' This also removes it from the public listing.'
            : '')
        "
        confirmLabel="Remove image"
        [busy]="busy()"
        (confirmed)="remove(item)"
        (cancelled)="confirmDelete.set(null)"
      />
    }
  `,
})
export class StudioMediaEditorComponent implements OnInit, OnDestroy {
  readonly story = input(false);
  /** The game's studio route, `/api/workspaces/{workspaceId}/games/{gameId}`. */
  readonly base = input.required<string>();
  /** The workspace may publish now: uploads and edits. Removing needs only an editing role. */
  readonly canEdit = input(false);
  /** Storage and processing can take uploads (the `publishing` feature). */
  readonly canUpload = input(true);
  readonly isPublic = input(false);
  /** The images players can see changed: the game has a new metadata revision. */
  readonly changed = output<void>();

  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly adding = viewChild(StudioMediaUploadComponent);
  private readonly rows = viewChildren(StudioMediaItemComponent);

  protected readonly items = signal<StudioMedia[]>([]);
  protected readonly limits = signal<MediaLimits>(DEFAULT_MEDIA_LIMITS);
  protected readonly loading = signal(true);
  protected readonly loadError = signal('');
  protected readonly actionError = signal('');
  protected readonly busy = signal(false);
  protected readonly confirmDelete = signal<StudioMedia | null>(null);
  protected readonly gallery = computed(() => this.items().filter((item) => item.kind !== 'logo'));
  readonly hasArtwork = computed(() => this.items().some((item) => item.status === 'Ready'));

  private readonly polling = new Set<string>();
  private destroyed = false;

  ngOnInit(): void {
    void this.load();
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  protected reload(): void {
    this.loading.set(true);
    void this.load();
  }

  private async load(): Promise<void> {
    this.loadError.set('');
    try {
      const list = await firstValueFrom(
        this.http.get<StudioMediaList>(`${this.base()}/media`, inlineErrors())
      );
      if (this.destroyed) return;
      this.items.set(list.items);
      this.limits.set(list.limits ?? DEFAULT_MEDIA_LIMITS);
      for (const item of list.items) if (inFlight(item)) void this.follow(item.id);
    } catch (error) {
      this.loadError.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  protected uploaded(item: StudioMedia): void {
    this.items.update((items) => [...items, item]);
    void this.follow(item.id);
  }

  protected textSaved(item: StudioMedia): void {
    this.replace(item);
    if (item.status === 'Ready') this.changed.emit();
  }

  hasEdits(): boolean {
    return !!this.adding()?.hasEdits() || this.rows().some((row) => row.hasEdits());
  }

  /** Follows one upload until the processor has accepted or refused it. */
  private async follow(id: string): Promise<void> {
    if (this.polling.has(id)) return;
    this.polling.add(id);
    try {
      const item = await poll(
        () =>
          firstValueFrom(
            this.http.get<StudioMedia>(
              `${this.base()}/media/${encodeURIComponent(id)}`,
              inlineErrors()
            )
          ),
        (value) => {
          if (value.status !== 'Ready') this.replace(value);
          return !inFlight(value);
        },
        { deadlineMs: POLL_DEADLINE_MS, active: () => !this.destroyed }
      );
      if (item?.status === 'Failed') {
        this.toast.error(processingErrorMessage(item.errorCode, this.limits()));
      } else if (item) {
        // A new logo replaces the old one: read the whole list again.
        await this.load();
        this.toast.success(item.kind === 'logo' ? 'The new logo is ready.' : 'The image is ready.');
        this.changed.emit();
      }
    } catch {
      // Removed meanwhile, or no access any more: the list shows its last known state.
    } finally {
      this.polling.delete(id);
    }
  }

  protected async move(item: StudioMedia, step: -1 | 1): Promise<void> {
    const order = this.gallery().map((entry) => entry.id);
    const from = order.indexOf(item.id);
    const to = from + step;
    if (this.busy() || from < 0 || to < 0 || to >= order.length) return;
    [order[from], order[to]] = [order[to], order[from]];
    this.busy.set(true);
    this.actionError.set('');
    try {
      const list = await firstValueFrom(
        this.http.put<StudioMediaList>(
          `${this.base()}/media/order`,
          { mediaIds: order },
          inlineErrors()
        )
      );
      this.items.set(list.items);
      if (this.items().some((entry) => entry.status === 'Ready' && entry.kind !== 'logo'))
        this.changed.emit();
    } catch (error) {
      this.actionError.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected async remove(item: StudioMedia): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.actionError.set('');
    try {
      await firstValueFrom(
        this.http.delete(`${this.base()}/media/${encodeURIComponent(item.id)}`, inlineErrors())
      );
      this.items.update((items) => items.filter((entry) => entry.id !== item.id));
      this.toast.success('Image removed.');
      if (item.status === 'Ready') this.changed.emit();
    } catch (error) {
      this.actionError.set(errorMessage(error));
    } finally {
      this.confirmDelete.set(null);
      this.busy.set(false);
    }
  }

  private replace(item: StudioMedia): void {
    this.items.update((items) => items.map((entry) => (entry.id === item.id ? item : entry)));
  }
}
