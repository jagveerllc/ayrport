import type { MediaImage, MediaKind } from '@/features/games/game-media';

export type MediaStatus = 'Pending' | 'Processing' | 'Ready' | 'Failed';

/** An image in the studio, with its processing status. */
export interface StudioMedia {
  id: string;
  kind: MediaKind;
  position: number;
  altText: string;
  caption: string | null;
  createdAt: string;
  status: MediaStatus;
  errorCode: string | null;
  image: MediaImage | null;
}

export interface MediaLimits {
  maxBytes: number;
  maxSvgBytes?: number;
  maxGalleryImages: number;
  maxAltText: number;
  maxCaption: number;
  maxSide: number;
  maxPixels: number;
  minLogoSide: number;
  minGalleryLongSide: number;
  minGalleryShortSide: number;
}

export interface StudioMediaList {
  items: StudioMedia[];
  limits: MediaLimits;
}

/** The limits, until the API's own arrive with the list. */
export const DEFAULT_MEDIA_LIMITS = {
  maxBytes: 16 * 1024 * 1024,
  maxSvgBytes: 512 * 1024,
  maxGalleryImages: 8,
  maxAltText: 250,
  maxCaption: 200,
  maxSide: 8192,
  maxPixels: 25_000_000,
  minLogoSide: 128,
  minGalleryLongSide: 320,
  minGalleryShortSide: 180,
} satisfies MediaLimits;

export const maxSvgKiB = (limits: MediaLimits): number =>
  (limits.maxSvgBytes ?? DEFAULT_MEDIA_LIMITS.maxSvgBytes) / 1024;

/** Why the processor didn't accept an upload that the server took: a code on the image, not a refused request. */
export function processingErrorMessage(
  code: string | null,
  limits: MediaLimits = DEFAULT_MEDIA_LIMITS
): string {
  switch (code) {
    case 'image-too-large':
      return `Images can be at most ${limits.maxBytes / 1048576} MiB, and SVG drawings ${maxSvgKiB(limits)} KiB.`;
    case 'unsupported-image':
      return 'Choose a PNG, JPEG or WebP image. In a gallery, SVG works too.';
    case 'invalid-image':
      return (
        'This file isn’t a single, complete still image. Export it again as a PNG, JPEG or WebP, ' +
        'without animation or anything appended.'
      );
    case 'image-dimensions':
      return (
        `This image’s size isn’t accepted: logos need at least ${limits.minLogoSide} × ` +
        `${limits.minLogoSide} pixels, gallery images at least ${limits.minGalleryLongSide} × ` +
        `${limits.minGalleryShortSide}, and no image may be over ${limits.maxSide} pixels on a side.`
      );
    case 'invalid-audio':
      return (
        'This file can’t be read as one MP3 or PCM WAV recording of up to 15 minutes, or the ' +
        'excerpt ends after it. Export it again, or choose another excerpt.'
      );
    case 'retained-quota-exceeded':
      return (
        'This workspace’s storage allowance is used up. Delete an old version or picture, ' +
        'then upload it again.'
      );
  }
  return 'The file couldn’t be processed. Try another export of it.';
}

/** Still being checked and converted. */
export const inFlight = (item: StudioMedia): boolean =>
  item.status === 'Pending' || item.status === 'Processing';
