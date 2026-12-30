/** Coordinates are pixels on the artboard. Path points are fractions of their layer bounds. */
export interface Point {
  x: number;
  y: number;
}

export interface Pose extends Point {
  rotation: number;
  opacity: number;
}

export interface Keyframe extends Pose {
  /** Thousandths of one trip through the loop. Zero is always the base pose. */
  at: number;
}

export interface Artwork {
  version: 1;
  name: string;
  width: number;
  height: number;
  duration: number;
  alt: string;
  credit: string;
  layers: Layer[];
  images: Original[];
}

export interface Original {
  id: string;
  bytes: string;
  credit: string;
}

export type Content =
  | { kind: 'rectangle' | 'ellipse' }
  | { kind: 'path'; points: Point[]; closed: boolean; line: number }
  | { kind: 'text'; text: string; font: 'sans-serif' | 'serif' | 'monospace'; bold: boolean }
  | {
      kind: 'image';
      original: string;
      crop: { left: number; top: number; right: number; bottom: number };
      brightness: number;
      contrast: number;
      saturation: number;
    };

export interface Layer extends Pose {
  id: string;
  name: string;
  width: number;
  height: number;
  hidden: boolean;
  group: string;
  fill: string;
  gradient: string;
  mask: 'none' | 'ellipse' | 'diamond' | 'round';
  content: Content;
  keys: Keyframe[];
}

export interface ArtEdit {
  id: string;
  x?: number;
  y?: number;
  width?: number;
  height?: number;
  rotation?: number;
  fill?: string;
  gradient?: string;
}

export const maxLayers = 64;
export const maxProjectBytes = 32 * 1024 * 1024;
export const maxImageBytes = 16 * 1024 * 1024;
export const id = () => crypto.randomUUID();

export function blank(width = 1600, height = 900): Artwork {
  return {
    version: 1,
    name: 'Untitled',
    width,
    height,
    duration: 6,
    alt: '',
    credit: '',
    layers: [],
    images: [],
  };
}

export function layer(
  name: string,
  content: Content,
  x: number,
  y: number,
  width: number,
  height: number,
  fill = '#f86e4f',
  gradient = ''
): Layer {
  return {
    id: id(),
    name,
    content,
    x,
    y,
    width,
    height,
    fill,
    gradient,
    rotation: 0,
    opacity: 1,
    mask: 'none',
    hidden: false,
    group: '',
    keys: [],
  };
}

export function pose({ x, y, rotation, opacity }: Pose): Pose {
  return { x, y, rotation, opacity };
}

export function stops(item: Layer): Keyframe[] {
  const base = pose(item);
  return [
    { ...base, at: 0 },
    ...item.keys,
    ...(item.keys.at(-1)?.at === 1000 ? [] : [{ ...base, at: 1000 }]),
  ];
}

/** Shared interpolation for the inspector, stage, hit tests, mask and PNG. SVG uses the same stops. */
export function sample(item: Layer, at: number): Layer {
  if (!item.keys.length || !at) return item;
  const frames = stops(item);
  const i = frames.findIndex((frame) => frame.at >= at);
  const left = frames[i - 1],
    right = frames[i];
  const t = (at - left.at) / (right.at - left.at);
  const mix = (field: keyof Pose) => left[field] + (right[field] - left[field]) * t;
  return { ...item, x: mix('x'), y: mix('y'), rotation: mix('rotation'), opacity: mix('opacity') };
}

/** Size and paint are global. Changing the pose away from zero writes only that keyframe. */
export function edit(item: Layer, change: Partial<Layer>, at: number): Layer {
  if (at === 0 || !['x', 'y', 'rotation', 'opacity'].some((k) => Object.hasOwn(change, k)))
    return { ...item, ...change };
  const frame = { ...pose({ ...sample(item, at), ...change }), at };
  const keys = [...item.keys.filter((k) => k.at !== at), frame].sort((a, b) => a.at - b.at);
  return { ...item, ...change, ...pose(item), keys };
}

export function check(
  ok: unknown,
  message = 'This artwork file is invalid or uses an unsupported feature.'
): asserts ok {
  if (!ok) throw new Error(message);
}

export function checkSize(width: number, height: number) {
  check(
    Number.isInteger(width) &&
      Number.isInteger(height) &&
      width > 0 &&
      height > 0 &&
      width <= 8192 &&
      height <= 8192 &&
      width * height <= 25_000_000,
    'Use whole pixels, up to 8,192 per side and 25 million in total.'
  );
}

function fields(obj: unknown, names: string) {
  const keys = names.split(' ');
  check(
    obj &&
      typeof obj === 'object' &&
      Object.keys(obj).length === keys.length &&
      keys.every((k) => Object.hasOwn(obj, k))
  );
}
const label = (s: string, max: number) => typeof s === 'string' && s.length <= max;
const validId = (s: string) => typeof s === 'string' && /^[a-zA-Z0-9_-]{1,64}$/.test(s);
const color = (s: string) => typeof s === 'string' && /^#[a-fA-F0-9]{6}$/.test(s);
const between = (n: number, a: number, b: number) => Number.isFinite(n) && n >= a && n <= b;

function checkPose(p: Pose) {
  check(
    between(p.x, -16384, 16384) &&
      between(p.y, -16384, 16384) &&
      between(p.rotation, -360, 360) &&
      between(p.opacity, 0, 1),
    'Keep positions within ±16,384 pixels, rotation within ±360° and opacity between 0 and 1.'
  );
}

function checkContent(c: Content, originals: Set<string>) {
  check(c && typeof c === 'object');
  switch (c.kind) {
    case 'rectangle':
    case 'ellipse':
      fields(c, 'kind');
      break;
    case 'image': {
      fields(c, 'kind original crop brightness contrast saturation');
      check(originals.has(c.original));
      fields(c.crop, 'left top right bottom');
      const { left, top, right, bottom } = c.crop;
      check(
        [left, top, right, bottom].every((n) => between(n, 0, 99)) &&
          left + right < 100 &&
          top + bottom < 100,
        'Leave a visible area after cropping each side.'
      );
      check(
        [c.brightness, c.contrast, c.saturation].every((n) => between(n, 0, 200)),
        'Adjust colors between 0% and 200%.'
      );
      break;
    }
    case 'text':
      fields(c, 'kind text font bold');
      check(
        label(c.text, 500) &&
          ['sans-serif', 'serif', 'monospace'].includes(c.font) &&
          typeof c.bold === 'boolean'
      );
      break;
    case 'path':
      fields(c, 'kind points closed line');
      check(
        typeof c.closed === 'boolean' &&
          between(c.line, 1, 512) &&
          Array.isArray(c.points) &&
          c.points.length >= 2 &&
          c.points.length <= 512,
        'Use 2 to 512 points and a stroke between 1 and 512 pixels.'
      );
      for (const p of c.points) {
        fields(p, 'x y');
        check(between(p.x, 0, 1) && between(p.y, 0, 1));
      }
      break;
    default:
      throw new Error('Unknown layer type. Open a layered artwork project.');
  }
}

/** Strict schema at the file boundary and after every edit. Bytes are checked and decoded separately. */
export function validate(project: Artwork) {
  fields(project, 'version name width height duration alt credit layers images');
  check(
    project.version === 1 &&
      label(project.name, 100) &&
      label(project.alt, 250) &&
      label(project.credit, 200)
  );
  checkSize(project.width, project.height);
  check(between(project.duration, 0.1, 3600), 'A loop can last from 0.1 seconds to one hour.');
  check(
    Array.isArray(project.layers) &&
      project.layers.length <= maxLayers &&
      Array.isArray(project.images) &&
      project.images.length <= maxLayers,
    'Use up to 64 layers.'
  );
  const originals = new Set<string>(),
    ids = new Set<string>();
  for (const image of project.images) {
    fields(image, 'id bytes credit');
    check(
      validId(image.id) &&
        !originals.has(image.id) &&
        label(image.credit, 200) &&
        label(image.bytes, Math.ceil(maxImageBytes / 3) * 4)
    );
    originals.add(image.id);
  }
  for (const item of project.layers) {
    fields(
      item,
      'id name content x y width height fill gradient rotation opacity mask hidden group keys'
    );
    check(
      validId(item.id) &&
        !ids.has(item.id) &&
        label(item.name, 100) &&
        typeof item.hidden === 'boolean' &&
        (item.group === '' || validId(item.group)) &&
        ['none', 'ellipse', 'diamond', 'round'].includes(item.mask)
    );
    ids.add(item.id);
    checkPose(item);
    check(
      between(item.width, 1, 16384) && between(item.height, 1, 16384),
      'Layer sizes can be 1 to 16,384 pixels.'
    );
    check(
      color(item.fill) && (item.gradient === '' || color(item.gradient)),
      'Use colors in #RRGGBB format.'
    );
    checkContent(item.content, originals);
    check(
      Array.isArray(item.keys) && item.keys.length <= 62,
      'Use at most 62 keyframes per layer.'
    );
    let previous = 0;
    for (const frame of item.keys) {
      fields(frame, 'at x y rotation opacity');
      checkPose(frame);
      check(Number.isInteger(frame.at) && between(frame.at, previous + 1, 1000));
      previous = frame.at;
    }
  }
}

export function selectedEdits(project: Artwork, ids: string[], at: number): ArtEdit[] {
  return project.layers
    .filter((l) => ids.includes(l.id))
    .map((layer) => {
      const { id, x, y, width, height, rotation, fill, gradient, content } = sample(layer, at);
      return {
        id,
        x,
        y,
        width,
        height,
        rotation,
        ...(content.kind === 'image' ? {} : { fill, gradient }),
      };
    });
}

/** External suggestions may change selected geometry and paint only. Never partially apply a proposal. */
export function proposed(project: Artwork, ids: string[], at: number, edits: unknown): Artwork {
  const allowed = selectedEdits(project, ids, at);
  check(
    Array.isArray(edits) && edits.length > 0 && edits.length <= allowed.length,
    'Select layers before applying changes.'
  );
  const changes = new Map<string, ArtEdit>();
  for (const value of edits) {
    check(
      value && typeof value === 'object' && !Array.isArray(value) && Object.hasOwn(value, 'id')
    );
    const target = allowed.find((layer) => layer.id === value.id);
    const keys = Object.keys(value);
    check(
      target &&
        !changes.has(value.id) &&
        keys.length > 1 &&
        keys.every((k) => Object.hasOwn(target, k)),
      'Only layout and color changes to selected layers are allowed.'
    );
    changes.set(value.id, value);
  }
  const next = {
    ...project,
    layers: project.layers.map((l) => (changes.has(l.id) ? edit(l, changes.get(l.id)!, at) : l)),
  };
  validate(next);
  return next;
}
