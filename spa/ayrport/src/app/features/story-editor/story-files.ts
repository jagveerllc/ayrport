import { slugify } from '@jagveerllc/platform/ui';
import { StoryError } from './story';

const LONGEST_SIDE = 2400;

/**
 * A picture as the story carries it. Photos are drawn again: smaller, and without what the camera wrote into the
 * file, such as where it was taken. Every reader could download that.
 */
export async function preparePicture(file: File): Promise<Blob> {
  if (file.type === 'image/svg+xml') return file;
  if (!/^image\/(png|jpeg|webp)$/.test(file.type))
    throw new StoryError('Choose a PNG, JPEG, WebP or SVG picture.');
  const picture = await createImageBitmap(file).catch(() => {
    throw new StoryError('This picture can’t be read. Export it again and choose the new file.');
  });
  const scale = Math.min(1, LONGEST_SIDE / Math.max(picture.width, picture.height));
  const canvas = document.createElement('canvas');
  canvas.width = Math.round(picture.width * scale);
  canvas.height = Math.round(picture.height * scale);
  canvas.getContext('2d')?.drawImage(picture, 0, 0, canvas.width, canvas.height);
  picture.close();
  // A browser that can't write WebP makes a PNG of it.
  const type = file.type === 'image/jpeg' ? file.type : 'image/webp';
  const drawn = await new Promise<Blob | null>((done) => canvas.toBlob(done, type, 0.9));
  if (!drawn)
    throw new StoryError('This picture is too large for this browser. Choose a smaller one.');
  return drawn;
}

export async function sha256(file: Blob): Promise<string> {
  const hash = await crypto.subtle.digest('SHA-256', await file.arrayBuffer());
  return Array.from(new Uint8Array(hash), (byte) => byte.toString(16).padStart(2, '0')).join('');
}

/** How long a sound lasts, in whole seconds. Zero when the browser can't play it. */
export function soundSeconds(url: string): Promise<number> {
  return new Promise((done) => {
    const audio = new Audio();
    audio.onloadedmetadata = () => done(Number.isFinite(audio.duration) ? audio.duration : 0);
    audio.onerror = () => done(0);
    audio.src = url;
  }).then((seconds) => Math.ceil(seconds as number));
}

const EXTENSIONS: Record<string, string> = {
  'image/svg+xml': 'svg',
  'image/png': 'png',
  'image/webp': 'webp',
  'image/jpeg': 'jpg',
  'audio/mpeg': 'mp3',
};

/** A free path for a file in the package, after its own name. */
export function assetPath(name: string, type: string, taken: ReadonlySet<string>): string {
  const extension = EXTENSIONS[type];
  const folder = extension === 'mp3' ? 'audio' : 'art';
  const base = slugify(name.replace(/\.[^.]*$/, '')) || folder;
  for (let n = 1; ; n++) {
    const path = `${folder}/${base}${n > 1 ? `-${n}` : ''}.${extension}`;
    if (!taken.has(path)) return path;
  }
}
