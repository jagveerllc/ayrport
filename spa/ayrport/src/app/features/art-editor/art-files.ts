import { sha256 } from '@/shared/utils/sha256';
import {
  type Artwork,
  type Original,
  check,
  checkSize,
  id,
  maxImageBytes,
  maxProjectBytes,
  validate,
} from './art-project';

/** Immutable source objects are shared between undo states. Decoded pixels never go into project files. */
const pixels = new WeakMap<Original, ImageBitmap>();
export function bitmap(original: Original) {
  const image = pixels.get(original);
  check(image, 'Reopen the source image before exporting.');
  return image;
}

function format(data: Uint8Array<ArrayBuffer>) {
  const view = new DataView(data.buffer);
  const name = (i: number) => String.fromCharCode(...data.subarray(i, i + 4));
  if (
    data.length > 32 &&
    view.getUint32(0) === 0x89504e47 &&
    view.getUint32(4) === 0x0d0a1a0a &&
    name(12) === 'IHDR'
  ) {
    checkSize(view.getUint32(16), view.getUint32(20));
    for (let i = 8; i + 12 <= data.length; i += 12 + view.getUint32(i)) {
      check(name(i + 4) !== 'acTL', 'Use a still PNG.');
      if (name(i + 4) === 'IDAT') return 'image/png';
    }
  }
  if (data.length >= 30 && name(0) === 'RIFF' && name(8) === 'WEBP') {
    const little = (i: number) => view.getUint16(i, true);
    switch (name(12)) {
      case 'VP8X':
        check(!(data[20] & 2), 'Use a still WebP.');
        checkSize(1 + little(24) + data[26] * 65536, 1 + little(27) + data[29] * 65536);
        return 'image/webp';
      case 'VP8L': {
        const bits = view.getUint32(21, true);
        checkSize(1 + (bits & 16383), 1 + ((bits >>> 14) & 16383));
        return 'image/webp';
      }
      case 'VP8 ':
        checkSize(little(26) & 16383, little(28) & 16383);
        return 'image/webp';
    }
  }
  if (data[0] === 255 && data[1] === 216) {
    let i = 2;
    while (i + 9 < data.length && data[i] === 255) {
      if (data[i + 1] === 255) {
        i++;
        continue;
      }
      if ([192, 193, 194].includes(data[i + 1])) {
        checkSize(view.getUint16(i + 7), view.getUint16(i + 5));
        return 'image/jpeg';
      }
      const length = view.getUint16(i + 2);
      if (length < 2 || data[i + 1] === 218) break;
      i += 2 + length;
    }
  }
  throw new Error(
    'Choose a still PNG, JPEG or WebP. Linked pictures and SVG imports are unavailable.'
  );
}

async function decode(original: Original, bytes: Uint8Array<ArrayBuffer>) {
  check(bytes.length <= maxImageBytes, 'Choose an image of at most 16 MiB.');
  const type = format(bytes);
  const image = await createImageBitmap(new Blob([bytes], { type })).catch(() => null);
  check(image, 'Could not read these pixels. Try another image.');
  checkSize(image.width, image.height);
  pixels.set(original, image);
}

export async function readOriginal(file: File, credit: string) {
  check(file.size <= maxImageBytes, 'Choose an image of at most 16 MiB.');
  const data = new Uint8Array(await file.arrayBuffer());
  const chunks: string[] = [];
  for (let i = 0; i < data.length; i += 24576)
    chunks.push(btoa(String.fromCharCode(...data.subarray(i, i + 24576))));
  const original = { id: id(), credit, bytes: chunks.join('') };
  await decode(original, data);
  return original;
}

export function pixelCount(images: Original[]) {
  return images.reduce((sum, i) => sum + bitmap(i).width * bitmap(i).height, 0);
}

export interface LegacyImages {
  images: string[];
  versions: string[];
}

export interface ImageSources {
  image(versionId: string, sourceId: string, digest: string): void;
  retain(images: string[], versions?: string[]): void;
}

type StoredArtwork = Artwork & { references?: Record<string, string>; legacy?: LegacyImages };

export function filename(doc: Artwork) {
  return doc.name.replace(/[^\p{L}\p{N}_ -]+/gu, '').trim() || 'Artwork';
}

export function projectFile(doc: Artwork, references?: Map<string, string>, legacy?: LegacyImages) {
  const content: StoredArtwork = { ...doc };
  if (references?.size) content.references = Object.fromEntries(references);
  if (legacy) content.legacy = legacy;
  return new File([stored(content)], filename(doc) + '.ayr-art.json', {
    type: 'application/json',
  });
}

export function stored(project: Artwork) {
  const bytes = new TextEncoder().encode(JSON.stringify(project));
  check(
    bytes.length <= maxProjectBytes,
    'Keep the project under 32 MiB. Try smaller source images.'
  );
  return bytes;
}

export function checkImages(images: Original[]) {
  check(pixelCount(images) <= 40_000_000, 'Use up to 40 megapixels of source images per project.');
}

export function originalBytes(image: Original): Uint8Array<ArrayBuffer> {
  const raw = atob(image.bytes);
  const bytes = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
  return bytes;
}

export async function readProject(file: File, sources?: ImageSources): Promise<Artwork> {
  check(file.size <= maxProjectBytes, 'Choose a project up to 32 MiB.');
  let content: StoredArtwork;
  try {
    content = JSON.parse(await file.text());
  } catch {
    throw new Error('Choose an .ayr-art.json project.');
  }
  // Keep Library identifiers outside the editable document and portable downloads.
  check(content && typeof content === 'object');
  const { references, legacy, ...doc } = content;
  validate(doc);
  if (references !== undefined || legacy !== undefined)
    check(
      sources,
      'Open the linked project from Library or choose a self-contained local project.'
    );
  const ids = new Set(doc.images.map((image) => image.id));
  if (references !== undefined) {
    check(references && typeof references === 'object' && !Array.isArray(references));
    for (const [id, version] of Object.entries(references))
      check(ids.delete(id) && typeof version === 'string' && version.length > 0);
  }
  if (legacy !== undefined) {
    check(legacy && typeof legacy === 'object' && Object.keys(legacy).length === 2);
    check(
      Array.isArray(legacy.images) &&
        legacy.images.length > 0 &&
        legacy.images.every((id) => ids.delete(id))
    );
    check(
      Array.isArray(legacy.versions) &&
        legacy.versions.length > 0 &&
        legacy.versions.every((id) => typeof id === 'string' && id.length > 0)
    );
    sources?.retain(legacy.images, legacy.versions);
  } else if (!references) sources?.retain([...ids]);
  const decoded: Original[] = [];
  for (const image of doc.images) {
    check(
      image.bytes.length % 4 === 0 && !/[^A-Za-z0-9+/=]/.test(image.bytes),
      'A stored picture is invalid.'
    );
    const bytes = originalBytes(image);
    if (sources && references && Object.hasOwn(references, image.id))
      sources.image(references[image.id], image.id, await sha256(new Blob([bytes])));
    await decode(image, bytes);
    decoded.push(image);
    checkImages(decoded);
  }
  stored(doc);
  return doc;
}
