/** Ember v1. Integer metres along track, decimetres across. */
export interface Point {
  id: string;
  z: number;
  x: number;
  y: number;
}
export type Kind = 'gate' | 'checkpoint' | 'hazard' | 'pickup';
export interface Marker {
  id: string;
  kind: Kind;
  z: number;
  x: number;
  width: number;
  swing: number;
  period: number;
}
export interface Fork {
  start: number;
  end: number;
  rise: number;
}
export interface Level {
  id: string;
  name: string;
  hint: string;
  grip: number;
  acceleration: number;
  camera: 'chase' | 'steady';
  assist: boolean;
  controls: 'one-thumb' | 'buttons';
  points: Point[];
  markers: Marker[];
  fork: Fork | null;
  clean: boolean;
  gold: number;
}
export interface EmberProject {
  format: 'game/project.v1';
  kit: 'ember-v1';
  simulation: 1;
  seed: number;
  progression: 'course.v1';
  assets: { art: string };
  bindings: { left: 'ArrowLeft'; right: 'ArrowRight'; brake: 'Space'; restart: 'KeyR' };
  levels: Level[];
  challenge: { slug: string; objective: string; level: string; seconds: number };
}

const bindings: EmberProject['bindings'] = {
  left: 'ArrowLeft',
  right: 'ArrowRight',
  brake: 'Space',
  restart: 'KeyR',
};
const art = 'a60ad941c11e3282b0082b41eb44ddf4ffc9f47683eef4c164c8cac1f338de88';

const route = (...points: [number, number, number][]): Point[] =>
  points.map(([z, x, y], i) => ({ id: 'bend-' + (i + 1), z, x, y }));
const marker = (
  kind: Kind,
  id: string,
  z: number,
  x: number,
  width: number,
  swing = 0,
  period = 180
): Marker => ({ id, kind, z, x, width, swing, period });

export function starter(): EmberProject {
  return {
    format: 'game/project.v1',
    kit: 'ember-v1',
    simulation: 1,
    seed: 1707,
    progression: 'course.v1',
    assets: { art },
    bindings: { ...bindings },
    challenge: {
      slug: 'ember-pass',
      level: 'rim',
      seconds: 16,
      objective: 'Fly through every arch on the canyon rim in 16 seconds.',
    },
    levels: [
      {
        id: 'rim',
        name: 'Ember Pass',
        hint: 'Aim between the twin posts. Drag to steer.',
        grip: 9,
        acceleration: 5,
        camera: 'steady',
        assist: true,
        controls: 'one-thumb',
        gold: 13,
        clean: false,
        fork: null,
        points: route(
          [0, 0, 0],
          [48, 6, -5],
          [96, -5, -12],
          [154, 8, -15],
          [210, -7, -22],
          [260, 0, -25]
        ),
        markers: [
          marker('gate', 'gate-1', 34, 0, 60),
          marker('pickup', 'spark-1', 60, 15, 25),
          marker('gate', 'gate-2', 83, 14, 46),
          marker('checkpoint', 'flag-1', 110, 0, 80),
          marker('gate', 'gate-3', 143, -21, 36),
          marker('pickup', 'spark-2', 170, -18, 26),
          marker('gate', 'gate-4', 201, 12, 46),
          marker('gate', 'gate-5', 240, 0, 52),
        ],
      },
      {
        id: 'divide',
        name: 'Sky Divide',
        hint: 'Left for a boost and gems. Right for a checkpoint.',
        grip: 7,
        acceleration: 7,
        camera: 'chase',
        assist: false,
        controls: 'one-thumb',
        gold: 15,
        clean: false,
        fork: { start: 90, end: 202, rise: 4 },
        points: route(
          [0, 0, 0],
          [65, -9, -7],
          [126, 6, -13],
          [206, 5, -22],
          [276, -8, -29],
          [344, 6, -36]
        ),
        markers: [
          marker('gate', 'gate-1', 41, 19, 36),
          marker('gate', 'gate-2', 69, 0, 50),
          marker('pickup', 'spark-1', 108, -20, 32),
          marker('pickup', 'spark-2', 130, -24, 26),
          marker('checkpoint', 'flag-1', 145, 20, 40),
          marker('hazard', 'rock-1', 160, -14, 26),
          marker('pickup', 'spark-3', 184, -30, 20),
          marker('gate', 'gate-3', 241, -20, 35),
          marker('hazard', 'rock-2', 274, -18, 38),
          marker('gate', 'gate-4', 313, 20, 34),
        ],
      },
      {
        id: 'dusk',
        name: 'Dusk Slalom',
        hint: 'Clean run. Avoid striped barriers. Brake to change the timing.',
        grip: 6,
        acceleration: 9,
        camera: 'chase',
        assist: false,
        controls: 'buttons',
        gold: 15,
        clean: true,
        fork: null,
        points: route(
          [0, 0, 0],
          [52, 9, -6],
          [100, -2, -10],
          [168, 10, -17],
          [234, -10, -25],
          [280, 2, -30],
          [332, -6, -33]
        ),
        markers: [
          marker('gate', 'gate-1', 48, -22, 32),
          marker('hazard', 'sweep-1', 78, 8, 24, 17, 130),
          marker('gate', 'gate-2', 118, 21, 32),
          marker('hazard', 'sweep-2', 153, -10, 22, 18, 200),
          marker('pickup', 'spark-1', 174, 21, 26),
          marker('gate', 'gate-3', 216, -24, 30),
          marker('hazard', 'sweep-3', 246, 8, 22, 19, 120),
          marker('gate', 'gate-4', 285, 18, 34),
          marker('gate', 'gate-5', 322, -8, 32),
        ],
      },
    ],
  };
}

export function challenge(project: EmberProject): EmberProject {
  const level = project.levels.find((l) => l.id === project.challenge.level);
  if (!level) throw Error('Choose a course for the challenge.');
  return structuredClone({ ...project, levels: [level] });
}

// Shared with the isolated classic script. See test/creation/ember/validation.mjs.
const integer = (n: unknown, min: number, max: number): n is number =>
  typeof n === 'number' && Number.isInteger(n) && min <= n && n <= max;
const key = (id: unknown): id is string =>
  typeof id === 'string' && /^[a-z][a-z0-9-]{0,31}$/.test(id);
const record = (o: unknown, fields: string): boolean =>
  !!o &&
  typeof o === 'object' &&
  !Array.isArray(o) &&
  Object.keys(o).length === fields.split(' ').length &&
  fields.split(' ').every((k) => Object.hasOwn(o, k));
const line = (s: unknown, max: number): s is string =>
  typeof s === 'string' && s.length <= max && !/[\p{Cc}\p{Zl}\p{Zp}]/u.test(s);

function list<T extends { id: string }>(
  items: T[],
  min: number,
  max: number,
  check: (i: T) => boolean
) {
  return (
    Array.isArray(items) &&
    integer(items.length, min, max) &&
    Array.from(items).every((i) => key(i?.id) && check(i)) &&
    new Set(items.map((i) => i.id)).size === items.length
  );
}
function course(l: Level) {
  const f = l.fork;
  return (
    record(
      l,
      'id name hint grip acceleration camera assist controls points markers fork clean gold'
    ) &&
    line(l.name, 40) &&
    line(l.hint, 140) &&
    (l.camera === 'steady' || l.camera === 'chase') &&
    (l.controls === 'buttons' || l.controls === 'one-thumb') &&
    typeof l.assist === 'boolean' &&
    typeof l.clean === 'boolean' &&
    [l.grip, l.acceleration, l.gold].every(Number.isSafeInteger) &&
    (f === null ||
      (record(f, 'start end rise') && [f.start, f.end, f.rise].every(Number.isSafeInteger))) &&
    list(
      l.points,
      2,
      32,
      (p) => record(p, 'id z x y') && [p.x, p.y, p.z].every(Number.isSafeInteger)
    ) &&
    list(
      l.markers,
      0,
      48,
      (m) =>
        record(m, 'id kind z x width swing period') &&
        ['gate', 'checkpoint', 'pickup', 'hazard'].includes(m.kind) &&
        [m.z, m.x, m.width, m.swing, m.period].every(Number.isSafeInteger)
    )
  );
}

/** Permit unfinished settings and references in drafts, within a closed and bounded shape. */
export function isProject(data: unknown): data is EmberProject {
  const p = data as EmberProject;
  return (
    record(p, 'format kit simulation seed progression assets bindings levels challenge') &&
    p.format === 'game/project.v1' &&
    p.kit === 'ember-v1' &&
    p.simulation === 1 &&
    p.progression === 'course.v1' &&
    Number.isSafeInteger(p.seed) &&
    record(p.assets, 'art') &&
    p.assets.art === art &&
    record(p.bindings, 'left right brake restart') &&
    Object.entries(bindings).every(([k, v]) => p.bindings[k as keyof typeof bindings] === v) &&
    record(p.challenge, 'level objective seconds slug') &&
    line(p.challenge.slug, 64) &&
    line(p.challenge.objective, 200) &&
    Number.isSafeInteger(p.challenge.seconds) &&
    (p.challenge.level === '' || key(p.challenge.level)) &&
    list(p.levels, 1, 8, course)
  );
}

// Glider motion in 600ths of a metre per tick. Braking buys at most five
// steering ticks per metre. Starts and checkpoint retries have no lateral speed.
const turnLimit = 72;
const turnAcceleration = (grip: number) => 6 + 3 * grip;

function reachFromRest(metres: number, grip: number) {
  const ticks = 5 * Math.max(0, metres);
  const acceleration = turnAcceleration(grip);
  const ramp = Math.min(ticks, Math.floor(turnLimit / acceleration));
  return (acceleration * ramp * (ramp + 1)) / 2 + (ticks - ramp) * turnLimit;
}

// Cubic Hermite spans with level tangents at the control points.
function smooth(value: number) {
  const t = Math.max(0, Math.min(value, 1));
  return t * t * (3 - 2 * t);
}
export function sample(course: Level, z: number) {
  const points = course.points;
  let i = 1;
  while (i < points.length - 1 && points[i].z < z) i++;
  const a = points[i - 1],
    b = points[i];
  const t = smooth((z - a.z) / Math.max(1, b.z - a.z));
  const f = course.fork;
  const branch = f
    ? smooth((Math.min(z - f.start, f.end - z) * 4) / Math.max(1, f.end - f.start))
    : 0;
  return {
    x: a.x + (b.x - a.x) * t,
    y: a.y + (b.y - a.y) * t,
    z,
    split: branch * 4,
    rise: f ? f.rise * branch : 0,
  };
}

// Follow the reachable lateral interval from the start and every possible checkpoint.
// Coordinates here use the simulation's 600 units per metre. The split locks the side
// until the paths rejoin. A single tick of travel is allowed at the merge boundary.
export function unreachable(l: Level): Marker[] {
  if (!integer(l.grip, 1, 10)) return [];
  const missed = new Set<Marker>();
  const fork = l.fork;
  const limit = turnLimit * 5;
  for (const start of [{ x: 0, z: 0 }, ...l.markers.filter((m) => m.kind === 'checkpoint')]) {
    let z = start.z;
    let left = 60 * start.x;
    let right = left;
    for (const gate of l.markers) {
      if (gate.kind !== 'gate' || gate.z <= z) continue;
      const reach = z === start.z ? reachFromRest(gate.z - z, l.grip) : limit * (gate.z - z);
      let low = left - reach,
        high = right + reach;
      if (fork && z < fork.end && gate.z > fork.end) {
        const before = limit * Math.max(0, fork.start - z);
        const after = limit * (gate.z - fork.end) + turnLimit;
        if (left > before) low = Math.max(low, -after);
        if (right < -before) high = Math.min(high, after);
      }
      left = Math.max(low, 60 * gate.x - 30 * gate.width);
      right = Math.min(high, 60 * gate.x + 30 * gate.width);
      if (left > right) {
        missed.add(gate);
        break;
      }
      z = gate.z;
    }
  }
  return [...missed];
}

export function problems(data: unknown): string[] {
  if (!isProject(data))
    return ['Open an Ember v1 project with supported controls and course objects.'];
  const errors: string[] = [];
  if (!integer(data.seed, 0, 4294967295))
    errors.push('Choose an integer seed from 0 to 4294967295.');
  const c = data.challenge;
  if (!data.levels.some((l) => l.id === c.level))
    errors.push('Choose an existing course for the challenge.');
  if (!/^[a-z0-9]+(-[a-z0-9]+)*$/.test(c.slug))
    errors.push('Use lowercase letters, numbers and single hyphens in the slug.');
  if (!c.objective.trim()) errors.push('Write the challenge objective.');
  if (!integer(c.seconds, 5, 120)) errors.push('Set a challenge time of 5 to 120 seconds.');
  for (const l of data.levels) {
    const issue = (message: string) => errors.push((l.name || l.id) + ' · ' + message);
    if (!l.name.trim()) issue('Name this course.');
    if (!integer(l.grip, 1, 10) || !integer(l.acceleration, 1, 10))
      issue('Set grip and acceleration from 1 to 10.');
    if (!integer(l.gold, 5, 120)) issue('Set a gold medal time of 5 to 120 seconds.');
    const finish = l.points.at(-1)!.z;
    if (l.points[0].z !== 0 || !integer(finish, 80, 1000))
      issue('Start at 0 m and finish at 80–1000 m.');
    l.points.forEach((p, i) => {
      const prev = l.points[i - 1];
      if (!integer(p.x, -24, 24) || !integer(p.y, -200, 0))
        issue('Set ' + p.id + ' within ±24 m and elevation −200 to 0 m.');
      if (!prev) return;
      const gap = p.z - prev.z;
      if (gap < 20 || 2 * Math.abs(p.x - prev.x) > gap || 3 * Math.abs(p.y - prev.y) > gap)
        issue(
          'Allow 20 m, twice the bend and three times the elevation change before ' + p.id + '.'
        );
    });
    const f = l.fork;
    if (
      f &&
      (f.start < 20 || f.end > finish - 20 || f.end - f.start < 40 || !integer(f.rise, 1, 8))
    )
      issue('Unreachable fork. Leave 20 m at each end, 40 m between branches and 1–8 m rise.');
    if (!l.markers.some((m) => m.kind === 'gate')) issue('Place at least one gate.');
    let z = 0;
    for (const m of l.markers) {
      if (m.z - z < 5 || m.z > finish - 5)
        issue('Leave 5 m between ' + m.id + ' and its neighbours, start and finish.');
      z = m.z;
      if (
        !integer(m.width, 8, m.kind === 'hazard' ? 40 : 80) ||
        m.swing < 0 ||
        2 * (Math.abs(m.x) + m.swing) + m.width > 80
      )
        issue('Resize or move ' + m.id + ' to fit inside the track.');
      if (!integer(m.period, 60, 360) || (m.kind !== 'hazard' && m.swing !== 0))
        issue('Only hazards may swing. Set ' + m.id + ' to a period of 60–360 ticks.');
      if (
        f &&
        z >= f.start &&
        z <= f.end &&
        (m.kind === 'gate' || Math.abs(m.x) * 2 < m.width + 2 * m.swing)
      )
        issue(
          'Unreachable fork object ' + m.id + '. Keep gates outside and other objects on one side.'
        );
    }
    for (const gate of unreachable(l))
      issue('Unreachable gate ' + gate.id + '. Widen it or allow more distance to steer.');
  }
  return errors;
}
