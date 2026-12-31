import { HttpClient } from '@angular/common/http';
import {
  Directive,
  DestroyRef,
  ElementRef,
  booleanAttribute,
  effect,
  inject,
  input,
  output,
} from '@angular/core';
import type { Subscription } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { Instance } from '@/core/instance';
import { nearScreen } from '@/shared/utils/near-screen';

/** A graphic can have an animated SVG full rendition and still WebP previews. */
export interface Rendition {
  url: string;
  mediaType?: string;
  animated?: boolean;
  width: number;
  height: number;
}

export type MediaKind = 'logo' | 'illustration' | 'screenshot';

/**
 * A ready work image, as the API returns it. `public` means the URLs need no credentials (anonymous play is
 * allowed); otherwise the bytes must be fetched with the signed-in person's token.
 */
export interface MediaImage {
  id: string;
  kind: MediaKind;
  altText: string;
  caption: string | null;
  public: boolean;
  renditions: { full: Rendition; preview?: Rendition; thumb?: Rendition; tile?: Rendition };
}

/** A work's publisher-uploaded media: its logo and ordered gallery. The catalog sends only the first image. */
export interface WorkMedia {
  logo: MediaImage | null;
  gallery: MediaImage[];
}

/** The whole picture for a place where nothing may keep moving: a moving drawing has a still copy. */
export function still({ renditions: { full, preview } }: MediaImage): Rendition {
  return (full.animated && preview) || full;
}

/** The smallest rendition that is at least a thumbnail. */
export function thumbnail(image: MediaImage): Rendition {
  return image.renditions.thumb ?? image.renditions.preview ?? image.renditions.full;
}

export function kindLabel(kind: MediaKind): string {
  return kind === 'screenshot'
    ? $localize`Gameplay screenshot`
    : kind === 'logo'
      ? $localize`Logo`
      : $localize`Illustration`;
}

/**
 * Sets an `<img>`'s source to a media URL. Public media is a plain `src`, cacheable by the browser. Anything
 * else goes through `HttpClient`, so the auth interceptor adds the bearer token a plain `<img>` request would
 * lack, and is shown from a blob URL that is revoked when the image changes or goes away.
 */
@Directive({
  selector: 'img[appMediaSrc]',
  host: { '(error)': 'mediaError.emit()' },
})
export class MediaSrcDirective {
  readonly appMediaSrc = input.required<string | null | undefined>();
  readonly mediaPublic = input(false);
  /** Optional artwork can fail silently when the caller provides a fallback. */
  readonly mediaOptional = input(false);
  /** It loads once it is near the screen. */
  readonly mediaNear = input(false, { transform: booleanAttribute });
  /** The image couldn't be loaded: the caller shows its fallback. */
  readonly mediaError = output<void>();

  private readonly http = inject(HttpClient);
  // Content can still be marked public after an instance becomes members only.
  private readonly publicAccess = inject(Instance).publicAccess;
  private readonly image = inject<ElementRef<HTMLImageElement>>(ElementRef).nativeElement;
  private readonly near = nearScreen();
  private objectUrl: string | null = null;

  constructor() {
    effect((onCleanup) => {
      const url = this.mediaNear() && !this.near() ? null : this.appMediaSrc();
      const isPublic = this.publicAccess && this.mediaPublic();
      this.release();
      if (!url) {
        this.image.removeAttribute('src');
        return;
      }
      if (isPublic) {
        this.image.src = url;
        return;
      }
      this.image.removeAttribute('src');
      const options = this.mediaOptional() ? inlineErrors() : {};
      const request: Subscription = this.http
        .get(url, { ...options, responseType: 'blob' })
        .subscribe({
          next: (blob) => {
            this.release();
            this.objectUrl = URL.createObjectURL(blob);
            this.image.src = this.objectUrl;
          },
          error: () => this.mediaError.emit(),
        });
      onCleanup(() => request.unsubscribe());
    });
    inject(DestroyRef).onDestroy(() => this.release());
  }

  private release(): void {
    if (this.objectUrl) URL.revokeObjectURL(this.objectUrl);
    this.objectUrl = null;
  }
}
