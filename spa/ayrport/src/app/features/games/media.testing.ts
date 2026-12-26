/**
 * Test helpers for game media. Not imported by application code.
 */
import type { MediaImage, MediaKind } from './game-media';

/** A ready image whose renditions live under `/api/games/g-1/media/<id>/`. */
export function testImage(
  id: string,
  overrides: Partial<Omit<MediaImage, 'id'>> & { kind?: MediaKind } = {}
): MediaImage {
  const kind = overrides.kind ?? 'screenshot';
  const url = (rendition: string) => `/api/games/g-1/media/${id}/${rendition}`;
  return {
    id,
    kind,
    altText: `Alt text for ${id}`,
    caption: kind === 'logo' ? null : `Caption for ${id}`,
    public: true,
    renditions:
      kind === 'logo'
        ? { full: { url: url('full'), width: 512, height: 512 } }
        : {
            full: { url: url('full'), width: 1920, height: 1080 },
            preview: { url: url('preview'), width: 960, height: 540 },
            thumb: { url: url('thumb'), width: 480, height: 270 },
          },
    ...overrides,
  };
}

/** Stubs the blob URL API, which jsdom lacks, and returns the stubs. */
export function stubObjectUrls() {
  let next = 0;
  const created: string[] = [];
  const revoked: string[] = [];
  Object.defineProperty(URL, 'createObjectURL', {
    configurable: true,
    value: () => {
      const url = `blob:media-${++next}`;
      created.push(url);
      return url;
    },
  });
  Object.defineProperty(URL, 'revokeObjectURL', {
    configurable: true,
    value: (url: string) => revoked.push(url),
  });
  return { created, revoked };
}
