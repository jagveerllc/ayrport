// Images for the media specs (docs/media.md), built here so each has the bytes a spec needs: a plain PNG of a given
// size and colour, and the files the API must refuse (another format, data after the image, markup in a chunk, a
// broken image stream).
import { crc32, deflateSync } from 'node:zlib';

function chunk(type: string, data: Buffer): Buffer {
  const head = Buffer.alloc(8);
  head.writeUInt32BE(data.length, 0);
  head.write(type, 4, 'latin1');
  const crc = Buffer.alloc(4);
  crc.writeUInt32BE(crc32(Buffer.concat([head.subarray(4), data])), 0);
  return Buffer.concat([head, data, crc]);
}

const SIGNATURE = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);

/**
 * An RGB PNG filled with one colour. `text` adds a tEXt chunk before the pixels; `pixels: false` replaces the image
 * data with bytes that aren't a zlib stream (a well-formed container that no decoder can read).
 */
export function png(width: number, height: number, options: { rgb?: [number, number, number]; text?: string; pixels?: boolean } = {}): Buffer {
  const [r, g, b] = options.rgb ?? [40, 90, 200];
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(width, 0);
  ihdr.writeUInt32BE(height, 4);
  ihdr.writeUInt8(8, 8); // bit depth
  ihdr.writeUInt8(2, 9); // truecolour
  const row = Buffer.alloc(1 + width * 3);
  for (let x = 0; x < width; x++) row.set([r, g, b], 1 + x * 3);
  const raw = Buffer.concat(Array.from({ length: height }, () => row));
  const idat = options.pixels === false ? Buffer.from('these bytes are not a deflate stream at all, so no decoder can read them') : deflateSync(raw);
  return Buffer.concat([
    SIGNATURE,
    chunk('IHDR', ihdr),
    ...(options.text ? [chunk('tEXt', Buffer.from(`Comment\0${options.text}`, 'latin1'))] : []),
    chunk('IDAT', idat),
    chunk('IEND', Buffer.alloc(0)),
  ]);
}

/** A 16:9 gallery image, 640 × 360, in a colour of its own. */
export const screenshot = (rgb: [number, number, number] = [40, 90, 200]) => png(640, 360, { rgb });

/** A square logo, 256 × 256. */
export const logo = () => png(256, 256, { rgb: [230, 160, 40] });

/** A stand-alone graphic with a circle that moves from side to side. */
export const movingCircle = Buffer.from(`<svg xmlns="http://www.w3.org/2000/svg" width="400" height="200" viewBox="0 0 400 200">
  <circle cx="50" cy="100" r="45" fill="#ffaa00">
    <animate attributeName="cx" values="50;350;50" dur="4s" repeatCount="indefinite"/>
  </circle>
</svg>`);
