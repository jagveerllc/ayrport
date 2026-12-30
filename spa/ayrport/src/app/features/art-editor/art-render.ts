import { bitmap } from './art-files';
import { type Artwork, type Layer, type Point, check, maxImageBytes, sample } from './art-project';

type Context = CanvasRenderingContext2D;

function outline(l: Layer, kind: string): Path2D {
  const path = new Path2D();
  const { width: w, height: h, content } = l;
  if (kind === 'ellipse') path.ellipse(w / 2, h / 2, w / 2, h / 2, 0, 0, 2 * Math.PI);
  else if (kind === 'round') path.roundRect(0, 0, w, h, Math.min(w, h) * 0.18);
  else if (kind === 'diamond') {
    path.moveTo(w / 2, 0);
    path.lineTo(w, h / 2);
    path.lineTo(w / 2, h);
    path.lineTo(0, h / 2);
    path.closePath();
  } else if (kind === 'path' && content.kind === 'path') {
    for (const p of content.points) path.lineTo(p.x * w, p.y * h);
    if (content.closed) path.closePath();
  } else path.rect(0, 0, w, h);
  return path;
}

function transform(ctx: Context, l: Layer) {
  ctx.translate(l.x + l.width / 2, l.y + l.height / 2);
  ctx.rotate((l.rotation * Math.PI) / 180);
  ctx.translate(-l.width / 2, -l.height / 2);
}

function paint(ctx: Context, doc: Artwork, l: Layer) {
  const { width: w, height: h, content } = l;
  transform(ctx, l);
  if (l.mask !== 'none') ctx.clip(outline(l, l.mask));
  ctx.globalAlpha = l.opacity;
  if (content.kind === 'image') {
    const image = bitmap(doc.images.find((i) => i.id === content.original)!);
    const { left, top, right, bottom } = content.crop;
    ctx.filter = `brightness(${content.brightness}%) contrast(${content.contrast}%) saturate(${content.saturation}%)`;
    ctx.drawImage(
      image,
      (left * image.width) / 100,
      (top * image.height) / 100,
      ((100 - left - right) * image.width) / 100,
      ((100 - top - bottom) * image.height) / 100,
      0,
      0,
      w,
      h
    );
    return;
  }
  if (l.gradient) {
    const gradient = ctx.createLinearGradient(0, 0, 0, h);
    gradient.addColorStop(0, l.fill);
    gradient.addColorStop(1, l.gradient);
    ctx.fillStyle = ctx.strokeStyle = gradient;
  } else ctx.fillStyle = ctx.strokeStyle = l.fill;
  if (content.kind === 'text') {
    const lines = content.text.split('\n');
    const size = h / lines.length;
    ctx.font = `${content.bold ? 'bold' : 'normal'} ${size * 0.9}px ${content.font}`;
    ctx.textBaseline = 'middle';
    lines.forEach((line, i) => ctx.fillText(line, 0, (i + 0.5) * size, w));
  } else if (content.kind === 'path' && !content.closed) {
    ctx.lineWidth = content.line;
    ctx.lineCap = ctx.lineJoin = 'round';
    ctx.stroke(outline(l, 'path'));
  } else ctx.fill(outline(l, content.kind));
}

export function hitTest(ctx: Context, l: Layer, p: Point, tolerance: number) {
  const x = p.x - l.x - l.width / 2,
    y = p.y - l.y - l.height / 2,
    r = (-l.rotation * Math.PI) / 180;
  const a = x * Math.cos(r) - y * Math.sin(r) + l.width / 2,
    b = x * Math.sin(r) + y * Math.cos(r) + l.height / 2;
  ctx.save();
  ctx.resetTransform();
  const path = outline(l, l.content.kind);
  const stroke = l.content.kind === 'path' && !l.content.closed;
  if (l.content.kind === 'path') ctx.lineWidth = l.content.line + tolerance;
  const inside =
    (l.mask === 'none' || ctx.isPointInPath(outline(l, l.mask), a, b)) &&
    (stroke ? ctx.isPointInStroke(path, a, b) : ctx.isPointInPath(path, a, b));
  ctx.restore();
  return inside;
}

/** The stage and file export share this compositor. Handles and guides are painted afterwards. */
export function render(ctx: Context, doc: Artwork, at: number, mask?: string[]) {
  ctx.clearRect(0, 0, doc.width, doc.height);
  if (mask) {
    ctx.fillStyle = 'white';
    ctx.fillRect(0, 0, doc.width, doc.height);
  }
  for (const item of doc.layers) {
    if (item.hidden || (mask && !mask.includes(item.id))) continue;
    ctx.save();
    if (mask) ctx.globalCompositeOperation = 'destination-out';
    paint(ctx, doc, sample(item, at));
    ctx.restore();
  }
}

export function handles(ctx: Context, l: Layer, unit: number, grips: boolean) {
  ctx.save();
  transform(ctx, l);
  ctx.strokeStyle = '#172039';
  ctx.lineWidth = 3 * unit;
  ctx.strokeRect(0, 0, l.width, l.height);
  ctx.strokeStyle = '#ffffff';
  ctx.lineWidth = 1.5 * unit;
  ctx.strokeRect(0, 0, l.width, l.height);
  ctx.fillStyle = 'white';
  ctx.strokeStyle = '#172039';
  if (grips)
    for (const x of [0, l.width])
      for (const y of [0, l.height]) {
        ctx.fillRect(x - 3 * unit, y - 3 * unit, 6 * unit, 6 * unit);
        ctx.strokeRect(x - 3 * unit, y - 3 * unit, 6 * unit, 6 * unit);
      }
  ctx.restore();
}

export async function png(doc: Artwork, at: number, name: string, mask?: string[]): Promise<File> {
  const canvas = document.createElement('canvas');
  canvas.width = doc.width;
  canvas.height = doc.height;
  const ctx = canvas.getContext('2d');
  check(ctx, 'This browser cannot render the artwork.');
  render(ctx, doc, at, mask);
  const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/png'));
  check(
    blob && blob.size <= maxImageBytes,
    'The PNG could not fit in 16 MiB. Reduce the canvas size.'
  );
  return new File([blob], name + '.png', { type: 'image/png' });
}
