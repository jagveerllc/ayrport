import type { Layer, Point } from './art-project';

function rotate(p: Point, degrees: number): Point {
  const radians = (degrees * Math.PI) / 180;
  const cos = Math.cos(radians),
    sin = Math.sin(radians);
  return { x: p.x * cos - p.y * sin, y: p.y * cos + p.x * sin };
}

/** Signed axes identify the corner independently of the layer's current rotation. */
export function corner(l: Layer, point: Point, tolerance: number): Point | undefined {
  const p = rotate(
    { x: point.x - l.x - l.width / 2, y: point.y - l.y - l.height / 2 },
    -l.rotation
  );
  if (
    Math.abs(Math.abs(p.x) - l.width / 2) > tolerance ||
    Math.abs(Math.abs(p.y) - l.height / 2) > tolerance
  )
    return;
  return { x: p.x < 0 ? -1 : 1, y: p.y < 0 ? -1 : 1 };
}

/** Keep the opposite corner fixed in artboard space. */
export function sizeFrom(l: Layer, corner: Point, delta: Point, proportional: boolean) {
  const local = rotate(delta, -l.rotation);
  let width = Math.max(1, l.width + local.x * corner.x);
  let height = Math.max(1, l.height + local.y * corner.y);
  if (proportional) {
    const scale = Math.max(width / l.width, height / l.height);
    width = l.width * scale;
    height = l.height * scale;
  }
  const shift = rotate(
    { x: ((width - l.width) * corner.x) / 2, y: ((height - l.height) * corner.y) / 2 },
    l.rotation
  );
  return {
    x: l.x + shift.x + (l.width - width) / 2,
    y: l.y + shift.y + (l.height - height) / 2,
    width,
    height,
  };
}
