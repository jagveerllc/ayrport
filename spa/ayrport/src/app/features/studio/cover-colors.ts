/** A color as OKLab has it, where equal steps look equal: how light it is, how strong, and its hue in radians. */
type Lch = [light: number, strong: number, hue: number];

const linear = (c: number) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
const encoded = (c: number) => (c <= 0.0031308 ? c * 12.92 : 1.055 * c ** (1 / 2.4) - 0.055);

function toLch(red: number, green: number, blue: number): Lch {
  const [r, g, b] = [red, green, blue].map((c) => linear(c / 255));
  const l = Math.cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
  const m = Math.cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
  const s = Math.cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
  const a = 1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s;
  const z = 0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s;
  const light = 0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s;
  return [light, Math.hypot(a, z), Math.atan2(z, a)];
}

/** `#rrggbb`, as strong as asked or as a screen can show. */
function toHex([light, strong, hue]: Lch): string {
  for (let chroma = strong; ; chroma -= 0.005) {
    const [a, b] = [Math.max(chroma, 0) * Math.cos(hue), Math.max(chroma, 0) * Math.sin(hue)];
    const l = (light + 0.3963377774 * a + 0.2158037573 * b) ** 3;
    const m = (light - 0.1055613458 * a - 0.0638541728 * b) ** 3;
    const s = (light - 0.0894841775 * a - 1.291485548 * b) ** 3;
    const rgb = [
      4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
      -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
      -0.0041960863 * l - 0.7034186147 * m + 1.707614701 * s,
    ];
    if (chroma > 0 && rgb.some((c) => c < -0.001 || c > 1.001)) continue;
    const digits = rgb.map((c) => Math.round(encoded(Math.min(Math.max(c, 0), 1)) * 255));
    return '#' + digits.map((c) => c.toString(16).padStart(2, '0')).join('');
  }
}

const HUES = 24;
const near = (hue: number) => [hue, (hue + 1) % HUES, (hue + HUES - 1) % HUES];

/**
 * Up to three colors to put a cover on, the most striking first. Each is a hue that much of the picture has, light and
 * strong enough to stand beside black or white words. None for a gray picture.
 *
 * @param pixels red, green, blue and alpha of each pixel, 0 to 255, of a small copy of the picture
 */
export function coverColors(pixels: ArrayLike<number>): string[] {
  const seen: Lch[] = [];
  const weights: number[] = [];
  const totals = new Array<number>(HUES).fill(0);
  const hueOf = (hue: number) => Math.floor(((hue + Math.PI) / (2 * Math.PI)) * HUES) % HUES;
  for (let at = 0; at < pixels.length; at += 4) {
    const color = toLch(pixels[at], pixels[at + 1], pixels[at + 2]);
    const [light, strong, hue] = color;
    const weight = pixels[at + 3] > 127 && light > 0.25 && light < 0.95 ? strong ** 1.5 : 0;
    seen.push(color);
    weights.push(weight);
    totals[hueOf(hue)] += weight;
  }
  const found: string[] = [];
  const spread = totals.map((own, hue) => {
    const [, next, before] = near(hue);
    return own + 0.6 * (totals[next] + totals[before]);
  });
  let most = 0;
  while (found.length < 3) {
    const best = spread.indexOf(Math.max(...spread));
    if (spread[best] <= Math.max(seen.length * 0.0012, most * 0.06)) break;
    most ||= spread[best];
    let [weight, x, y, light, strong] = [0, 0, 0, 0, 0];
    seen.forEach(([l, c, hue], i) => {
      if (!near(best).includes(hueOf(hue))) return;
      weight += weights[i];
      x += Math.cos(hue) * weights[i];
      y += Math.sin(hue) * weights[i];
      light += l * weights[i];
      strong += c * weights[i];
    });
    found.push(
      toHex([
        Math.min(Math.max(light / weight, 0.68), 0.82),
        Math.max((strong / weight) * 1.25, 0.17),
        Math.atan2(y, x),
      ])
    );
    // The next one is another color, not a shade of this one.
    for (let away = -2; away <= 2; away++) spread[(best + away + HUES) % HUES] = 0;
  }
  return found;
}

/** {@link coverColors} of a picture that the browser can show. */
export async function colorsOf(picture: Blob): Promise<string[]> {
  const url = URL.createObjectURL(picture);
  try {
    const image = new Image();
    image.src = url;
    await image.decode();
    const canvas = document.createElement('canvas');
    [canvas.width, canvas.height] = [64, 48];
    const context = canvas.getContext('2d', { willReadFrequently: true })!;
    context.drawImage(image, 0, 0, canvas.width, canvas.height);
    return coverColors(context.getImageData(0, 0, canvas.width, canvas.height).data);
  } finally {
    URL.revokeObjectURL(url);
  }
}
