import { HttpClient } from '@angular/common/http';
import { Component, computed, inject, input, model, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import {
  MediaImage,
  MediaKind,
  MediaSrcDirective,
  kindLabel,
  thumbnail,
} from '@/features/games/game-media';
import { type MediaLimits, type StudioMedia, processingErrorMessage } from './studio-media';

/** One image in the studio's list: how its check went, its text, its place in the gallery and its removal. */
@Component({
  selector: '[appStudioMediaItem]',
  imports: [FormsModule, MediaSrcDirective],
  host: { class: 'box p-3', '[attr.data-media-id]': 'item().id' },
  template: `
    <div class="flex flex-wrap gap-4">
      <div
        class="grid h-[4.5rem] w-32 shrink-0 place-items-center overflow-hidden rounded-md border border-line bg-surface-2"
      >
        @if (item().image; as image) {
          <img
            [class]="
              item().kind === 'logo' || story()
                ? 'h-full w-full object-contain'
                : 'h-full w-full object-cover'
            "
            [appMediaSrc]="thumb(image).url"
            [mediaPublic]="false"
            [alt]="image.altText"
            [width]="thumb(image).width"
            [height]="thumb(image).height"
          />
        } @else {
          <span class="px-2 text-center text-xs text-fg-3">{{ statusLabel() }}</span>
        }
      </div>
      <div class="min-w-0 flex-1">
        <p class="text-xs text-fg-3">
          {{ story() && item().kind === 'screenshot' ? 'Scene still' : kindLabel(item().kind) }}
          @if (story() && index() === 0 && item().kind !== 'logo') {
            · Cover
          }
          @if (item().kind !== 'logo') {
            · {{ index() + 1 }} of {{ count() }}
          }
          · <span data-testid="media-status">{{ statusLabel() }}</span>
        </p>
        @if (item().status === 'Failed') {
          <p class="mt-1 text-sm text-danger-fg">{{ failure() }}</p>
        }
        @if (editing()) {
          <form class="mt-2 space-y-2" (ngSubmit)="save()" #editForm="ngForm">
            <label class="block text-xs font-medium text-fg" [for]="'alt-' + item().id"
              >Alt text</label
            >
            <input
              class="input"
              [id]="'alt-' + item().id"
              name="altText"
              required
              [maxlength]="limits().maxAltText"
              [(ngModel)]="draftAlt"
            />
            @if (item().kind !== 'logo') {
              <label class="block text-xs font-medium text-fg" [for]="'caption-' + item().id"
                >Caption (optional)</label
              >
              <input
                class="input"
                [id]="'caption-' + item().id"
                name="caption"
                [maxlength]="limits().maxCaption"
                [(ngModel)]="draftCaption"
              />
              <label class="block text-xs font-medium text-fg" [for]="'kind-' + item().id"
                >Type</label
              >
              <select class="select" [id]="'kind-' + item().id" name="kind" [(ngModel)]="draftKind">
                <option value="screenshot">
                  {{ story() ? 'Scene still' : 'Gameplay screenshot' }}
                </option>
                <option value="illustration">
                  {{ story() ? 'Illustration or cover' : 'Illustration' }}
                </option>
              </select>
            }
            <div class="flex gap-2">
              <button
                type="submit"
                class="btn btn-primary"
                [disabled]="editForm.invalid || !draftAlt.trim() || busy()"
              >
                Save
              </button>
              <button type="button" class="btn btn-ghost" (click)="editing.set(false)">
                Cancel
              </button>
            </div>
          </form>
        } @else {
          <p class="mt-1 break-words text-sm text-fg">{{ item().altText }}</p>
          @if (item().caption) {
            <p class="mt-1 break-words text-sm text-fg-2">{{ item().caption }}</p>
          }
          <div class="mt-2 flex flex-wrap gap-x-4 gap-y-1">
            <button
              type="button"
              class="text-xs font-medium text-accent-fg disabled:cursor-not-allowed disabled:opacity-40"
              (click)="startEdit()"
              [disabled]="!canEdit() || busy()"
            >
              Edit text
            </button>
            @if (item().kind !== 'logo') {
              <button
                type="button"
                class="text-xs font-medium text-accent-fg disabled:cursor-not-allowed disabled:opacity-40"
                [attr.aria-label]="'Move earlier: ' + item().altText"
                (click)="moved.emit(-1)"
                [disabled]="!canEdit() || busy() || index() === 0"
              >
                Move earlier
              </button>
              <button
                type="button"
                class="text-xs font-medium text-accent-fg disabled:cursor-not-allowed disabled:opacity-40"
                [attr.aria-label]="'Move later: ' + item().altText"
                (click)="moved.emit(1)"
                [disabled]="!canEdit() || busy() || index() === count() - 1"
              >
                Move later
              </button>
            }
            <button
              type="button"
              class="text-xs font-medium text-danger-fg disabled:cursor-not-allowed disabled:opacity-40"
              (click)="removing.emit()"
              [disabled]="busy()"
            >
              Remove
            </button>
          </div>
        }
      </div>
    </div>
  `,
})
export class StudioMediaItemComponent {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  readonly item = input.required<StudioMedia>({ alias: 'appStudioMediaItem' });
  /** `/api/workspaces/{workspaceId}/games/{gameId}/media`. */
  readonly base = input.required<string>();
  readonly limits = input.required<MediaLimits>();
  readonly story = input(false);
  readonly canEdit = input(false);
  /** Its place in the gallery, from 0, and how many images are in it. */
  readonly index = input(0);
  readonly count = input(0);
  /** A change of any image is being saved. */
  readonly busy = model(false);
  readonly saved = output<StudioMedia>();
  readonly failed = output<string>();
  readonly moved = output<-1 | 1>();
  readonly removing = output<void>();

  protected readonly kindLabel = kindLabel;
  protected readonly editing = signal(false);
  protected draftAlt = '';
  protected draftCaption = '';
  protected draftKind: MediaKind = 'screenshot';
  protected readonly statusLabel = computed(
    () =>
      ({
        Pending: 'Processing…',
        Processing: 'Processing…',
        Failed: 'Not accepted',
        Ready: 'Ready',
      })[this.item().status]
  );

  protected thumb(image: MediaImage) {
    return this.story() ? (image.renditions.preview ?? image.renditions.full) : thumbnail(image);
  }

  protected failure(): string {
    return processingErrorMessage(this.item().errorCode, this.limits());
  }

  hasEdits(): boolean {
    const saved = this.item();
    return (
      this.editing() &&
      (saved.altText !== this.draftAlt ||
        (saved.caption ?? '') !== this.draftCaption ||
        (saved.kind !== 'logo' && saved.kind !== this.draftKind))
    );
  }

  protected startEdit(): void {
    const item = this.item();
    this.failed.emit('');
    this.draftAlt = item.altText;
    this.draftCaption = item.caption ?? '';
    this.draftKind = item.kind === 'logo' ? 'screenshot' : item.kind;
    this.editing.set(true);
  }

  protected async save(): Promise<void> {
    if (this.busy() || !this.draftAlt.trim()) return;
    const item = this.item();
    this.busy.set(true);
    this.failed.emit('');
    const altText = this.draftAlt.trim();
    const body =
      item.kind === 'logo'
        ? { altText, caption: null }
        : { altText, caption: this.draftCaption.trim() || null, kind: this.draftKind };
    try {
      const updated = await firstValueFrom(
        this.http.patch<StudioMedia>(
          `${this.base()}/${encodeURIComponent(item.id)}`,
          body,
          inlineErrors()
        )
      );
      this.editing.set(false);
      this.toast.success('Image details saved.');
      this.saved.emit(updated);
    } catch (error) {
      this.failed.emit(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
