import { Component, computed, effect, input, signal } from '@angular/core';
import { formatBytes } from '@jagveerllc/platform/i18n';
import { sha256 } from '@/shared/utils/sha256';

const TYPES: Record<string, string> = {
  png: 'image/png',
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
  webp: 'image/webp',
  avif: 'image/avif',
  gif: 'image/gif',
  wav: 'audio/wav',
  ogg: 'audio/ogg',
  mp3: 'audio/mpeg',
  m4a: 'audio/mp4',
  flac: 'audio/flac',
  webm: 'video/webm',
  mp4: 'video/mp4',
  mov: 'video/quicktime',
};
/** A type that shows or plays and does nothing else, by the name of the file. */
export const mediaType = (path: string): string => {
  const extension = path.slice(path.lastIndexOf('.') + 1).toLowerCase();
  return Object.hasOwn(TYPES, extension) ? TYPES[extension] : '';
};
export const mediaKind = (path: string) =>
  mediaType(path).split('/')[0] as 'image' | 'audio' | 'video' | '';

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
            class="max-h-80 max-w-full rounded-lg object-contain"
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
            ? 'This file couldn’t be loaded. Open the draft again.'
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
  protected readonly kind = computed(() => mediaKind(this.path()));
  protected readonly shown = signal<{ url: string; bytes: number } | null>(null);
  protected readonly failed = signal(false);
  protected readonly size = formatBytes;

  constructor() {
    effect((cleanup) => {
      const [hash, type] = [this.hash(), mediaType(this.path())];
      this.shown.set(null);
      this.failed.set(false);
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
        .catch(() => !gone && this.failed.set(true));
    });
  }
}
