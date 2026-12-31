import { Component, computed, effect, input, signal } from '@angular/core';
import { isNotFound } from '@jagveerllc/platform/http';
import { formatBytes } from '@jagveerllc/platform/i18n';
import { sha256 } from '@/shared/utils/sha256';
import { mediaKind, mediaType } from './media-type';

/** A picture, a sound or a video of a draft. Its own markup or type never counts: it is somebody's file. */
@Component({
  selector: 'app-kept-media',
  host: { class: 'block min-w-0' },
  template: `
    @if (shown(); as media) {
      @switch (kind()) {
        @case ('image') {
          <img
            [src]="media.url"
            [alt]="alt()"
            class="max-w-full rounded-lg object-contain"
            [class]="large() ? 'max-h-[75dvh]' : 'max-h-80'"
          />
        }
        @case ('audio') {
          <audio
            [src]="media.url"
            controls
            preload="metadata"
            class="w-full max-w-sm"
            [attr.aria-label]="path()"
          ></audio>
        }
        @case ('video') {
          <video
            [src]="media.url"
            controls
            muted
            playsinline
            preload="metadata"
            class="max-h-64 min-h-36 w-full object-contain"
            [attr.aria-label]="path()"
          ></video>
        }
      }
      <p class="mt-1 text-xs text-fg-3">{{ size(media.bytes) }}</p>
    } @else {
      <p class="text-sm text-fg-2" [attr.role]="failed() ? 'alert' : 'status'">
        {{
          failed()
            ? gone() && lost()
              ? lost()
              : 'This file couldn’t be loaded. Open the draft again.'
            : kind()
              ? 'Loading…'
              : 'There is nothing to show for this kind of file.'
        }}
      </p>
    }
  `,
})
export class KeptMedia {
  readonly path = input.required<string>();
  readonly hash = input.required<string>();
  readonly read = input.required<(hash: string) => Promise<Blob>>();
  readonly alt = input('');
  /** Somebody looks closer: a picture gets most of the window. */
  readonly large = input(false);
  /** What to say when the title doesn’t have it any more. */
  readonly lost = input('');
  protected readonly kind = computed(() => mediaKind(this.path()));
  protected readonly shown = signal<{ url: string; bytes: number } | null>(null);
  readonly failed = signal(false);
  protected readonly gone = signal(false);
  protected readonly size = formatBytes;

  constructor() {
    effect((cleanup) => {
      const [hash, type] = [this.hash(), mediaType(this.path())];
      this.shown.set(null);
      this.failed.set(false);
      this.gone.set(false);
      if (!type) return;
      let gone = false;
      let url = '';
      cleanup(() => {
        gone = true;
        if (url) URL.revokeObjectURL(url);
      });
      this.read()(hash)
        .then(async (blob) => {
          if (gone) return;
          if ((await sha256(blob)) !== hash) throw new Error('Another file came back.');
          if (gone) return;
          url = URL.createObjectURL(blob.slice(0, blob.size, type));
          this.shown.set({ url, bytes: blob.size });
        })
        .catch((error: unknown) => {
          if (gone) return;
          this.gone.set(isNotFound(error));
          this.failed.set(true);
        });
    });
  }
}
