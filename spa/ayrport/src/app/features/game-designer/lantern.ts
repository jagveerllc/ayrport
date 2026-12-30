/** Lantern v1. Positions are cells counted from the upper left of each room. */
export const COLS = 20;
export const ROWS = 10;
export interface Point {
  x: number;
  y: number;
}
export type Kind = 'spawn' | 'exit' | 'plate' | 'door' | 'checkpoint' | 'platform' | 'lantern';
export interface Entity extends Point {
  id: string;
  kind: Kind;
  to?: Point;
}
export interface Rule {
  id: string;
  trigger: 'plate' | 'collect';
  source?: string;
  count: number;
  door: string;
  seconds: number;
}
export interface Level {
  id: string;
  name: string;
  hint: string;
  tiles: string[];
  entities: Entity[];
  rules: Rule[];
}
export interface LanternProject {
  format: 'game/project.v1';
  kit: 'lantern-v1';
  simulation: 1;
  seed: number;
  jump: number;
  bindings: { left: 'ArrowLeft'; right: 'ArrowRight'; jump: 'Space'; restart: 'KeyR' };
  progression: 'checkpoint.v1';
  assets: { art: string };
  levels: Level[];
  challenge: { slug: string; objective: string; level: string; seconds: number };
}

const bindings: LanternProject['bindings'] = {
  left: 'ArrowLeft',
  right: 'ArrowRight',
  jump: 'Space',
  restart: 'KeyR',
};

const art = '6332cdbe643a6f60bf697011427dda4a044683cae9ef984c79053a669737937d';

export function starter(): LanternProject {
  const empty = '.'.repeat(COLS);
  return {
    format: 'game/project.v1',
    kit: 'lantern-v1',
    simulation: 1,
    seed: 1707,
    jump: 12,
    progression: 'checkpoint.v1',
    assets: { art },
    bindings: { ...bindings },
    challenge: {
      slug: 'lantern-run',
      objective: 'Jump up, then left onto the plate. Run right to the arch.',
      level: 'harbor',
      seconds: 45,
    },
    levels: [
      {
        id: 'harbor',
        name: 'Lantern Run',
        hint: 'Jump to the right ledge, then jump left onto the gold plate.',
        tiles: [
          empty,
          empty,
          empty,
          empty,
          '.####.........#.....',
          '..............#.....',
          '.......###....#.....',
          '..............#.....',
          empty,
          '####################',
        ],
        entities: [
          { id: 'spawn', kind: 'spawn', x: 1, y: 8 },
          { id: 'plate', kind: 'plate', x: 2, y: 3 },
          { id: 'door', kind: 'door', x: 14, y: 8 },
          { id: 'exit', kind: 'exit', x: 18, y: 8 },
          { id: 'checkpoint', kind: 'checkpoint', x: 11, y: 8 },
          { id: 'platform', kind: 'platform', x: 10, y: 7, to: { x: 12, y: 5 } },
          { id: 'flame-1', kind: 'lantern', x: 8, y: 5 },
          { id: 'flame-2', kind: 'lantern', x: 4, y: 3 },
          { id: 'flame-3', kind: 'lantern', x: 12, y: 8 },
        ],
        rules: [
          { id: 'open', trigger: 'plate', source: 'plate', count: 1, door: 'door', seconds: 0 },
        ],
      },
      {
        id: 'summit',
        name: 'The last crossing',
        hint: 'Collect all three lights. Cross the last gap in ten seconds.',
        tiles: [
          '.................#..',
          '.................#..',
          '.................#..',
          '.................#..',
          empty,
          '..........###...####',
          empty,
          '......##............',
          empty,
          '#####...............',
        ],
        entities: [
          { id: 'spawn', kind: 'spawn', x: 1, y: 8 },
          { id: 'exit', kind: 'exit', x: 19, y: 4 },
          { id: 'checkpoint', kind: 'checkpoint', x: 10, y: 4 },
          { id: 'door', kind: 'door', x: 17, y: 4 },
          { id: 'platform', kind: 'platform', x: 13, y: 6, to: { x: 15, y: 6 } },
          { id: 'flame-1', kind: 'lantern', x: 3, y: 8 },
          { id: 'flame-2', kind: 'lantern', x: 7, y: 6 },
          { id: 'flame-3', kind: 'lantern', x: 12, y: 4 },
        ],
        rules: [{ id: 'open', trigger: 'collect', count: 3, door: 'door', seconds: 10 }],
      },
    ],
  };
}

export function challenge(project: LanternProject): LanternProject {
  const level = project.levels.find((item) => item.id === project.challenge.level);
  if (!level) throw new Error('Choose a room for this challenge.');
  return structuredClone({ ...project, levels: [level] });
}

const kinds: Kind[] = ['spawn', 'exit', 'plate', 'door', 'platform', 'lantern', 'checkpoint'];
const integer = (n: unknown, min: number, max: number): n is number =>
  typeof n === 'number' && Number.isInteger(n) && min <= n && n <= max;
const key = (id: unknown): id is string =>
  typeof id === 'string' && /^[a-z][a-z0-9-]{0,31}$/.test(id);
const record = (o: unknown, fields: string): o is Record<string, unknown> =>
  !!o &&
  typeof o === 'object' &&
  !Array.isArray(o) &&
  Object.keys(o).every((k) => fields.split(' ').includes(k));
const line = (s: unknown, max: number): s is string =>
  typeof s === 'string' && s.length <= max && !/[\p{Cc}\p{Zl}\p{Zp}]/u.test(s);
const inside = (p: Point) => integer(p.x, 0, COLS - 1) && integer(p.y, 0, ROWS - 1);
const unique = (list: { id: string }[]) => new Set(list.map((i) => i.id)).size === list.length;

function room(level: Level) {
  return (
    record(level, 'id name hint tiles entities rules') &&
    key(level.id) &&
    line(level.name, 40) &&
    line(level.hint, 140) &&
    Array.isArray(level.tiles) &&
    level.tiles.length === ROWS &&
    Array.from(level.tiles).every((row) => typeof row === 'string' && /^[.#]{20}$/.test(row)) &&
    Array.isArray(level.entities) &&
    level.entities.length <= 40 &&
    Array.from(level.entities).every(
      (e) =>
        record(e, e?.kind === 'platform' ? 'id kind x y to' : 'id kind x y') &&
        key(e.id) &&
        kinds.includes(e.kind) &&
        inside(e) &&
        (e.kind !== 'platform' || (!!e.to && record(e.to, 'x y') && inside(e.to)))
    ) &&
    unique(level.entities) &&
    Array.isArray(level.rules) &&
    level.rules.length <= 16 &&
    Array.from(level.rules).every(
      (r) =>
        record(
          r,
          r?.trigger === 'plate'
            ? 'id trigger source count door seconds'
            : 'id trigger count door seconds'
        ) &&
        key(r.id) &&
        (r.trigger === 'collect' ||
          (r.trigger === 'plate' && (r.source === '' || key(r.source)))) &&
        (r.door === '' || key(r.door)) &&
        Number.isSafeInteger(r.seconds) &&
        Number.isSafeInteger(r.count)
    ) &&
    unique(level.rules)
  );
}

/** Allow unfinished settings and broken links to reopen, keeping the document shape and size bounded. */
export function isProject(data: unknown): data is LanternProject {
  const p = data as LanternProject;
  return (
    record(p, 'format kit simulation seed jump progression bindings assets challenge levels') &&
    p.format === 'game/project.v1' &&
    p.kit === 'lantern-v1' &&
    p.simulation === 1 &&
    p.progression === 'checkpoint.v1' &&
    Number.isSafeInteger(p.jump) &&
    Number.isSafeInteger(p.seed) &&
    record(p.assets, 'art') &&
    p.assets.art === art &&
    record(p.bindings, 'left right jump restart') &&
    Object.entries(bindings).every(([k, v]) => p.bindings[k as keyof typeof bindings] === v) &&
    record(p.challenge, 'slug level objective seconds') &&
    line(p.challenge.slug, 64) &&
    line(p.challenge.objective, 200) &&
    Number.isSafeInteger(p.challenge.seconds) &&
    (key(p.challenge.level) || p.challenge.level === '') &&
    Array.isArray(p.levels) &&
    integer(p.levels.length, 1, 8) &&
    Array.from(p.levels).every(room) &&
    unique(p.levels)
  );
}

/** Relative cell offsets at 60 ticks per second. Physics uses integer 96ths of a cell. */
export function arc(jump: number): Point[] {
  if (!integer(jump, 8, 16)) return [];
  const path: Point[] = [];
  for (let t = 0; t <= 4 * jump + 1; t++) {
    path.push({ x: (t * 10) / 96, y: (t * (t - 1 - 4 * jump)) / 192 });
  }
  return path;
}

const same = (a: Point, b: Point) => a.x === b.x && a.y === b.y;
const solid = (level: Level, p: Point) => level.tiles[p.y]?.[p.x] === '#';

/** Conservative jump envelope. A reachable support can launch another jump.
 * Flood only through empty cells inside a jump's envelope, counting moving
 * platforms along their paths. Doors can open once a trigger can be reached. */
export function unreachable(level: Level, jump: number): Entity[] {
  const start = level.entities.find((e) => e.kind === 'spawn');
  if (!start || !integer(jump, 8, 16)) return [];
  const index = (p: Point) => p.x + COLS * p.y;
  const doors = new Set(level.entities.filter((e) => e.kind === 'door').map(index));
  const supports = new Set<number>();
  for (const e of level.entities) {
    if (!e.to) continue;
    const dx = e.to.x - e.x,
      dy = e.to.y - e.y;
    const length = Math.max(1, Math.abs(dx), Math.abs(dy));
    for (let i = 0; i <= length; i++) {
      supports.add(
        index({
          x: e.x + Math.round((i * dx) / length),
          y: e.y - 1 + Math.round((i * dy) / length),
        })
      );
    }
  }
  const reach = new Set<number>();
  const queue: Point[] = [start];
  const closed = new Set<number>();
  const canTouch = (e: Entity) => reach.has(index(e));
  const path = arc(jump);
  const apex = Math.floor(-Math.min(...path.map((p) => p.y)) + 0.7);
  const range = path.at(-1)!.x;
  const lanterns = level.entities.filter((e) => e.kind === 'lantern');
  while (queue.length) {
    const base = queue.shift()!;
    if (closed.has(index(base))) continue;
    closed.add(index(base));
    const frontier = [base],
      seen = new Set<number>();
    while (frontier.length) {
      const p = frontier.pop()!;
      const n = index(p),
        rise = base.y - p.y;
      if (
        !inside(p) ||
        solid(level, p) ||
        doors.has(n) ||
        seen.has(n) ||
        rise > apex ||
        Math.abs(p.x - base.x) > range + 1.5 - Math.min(0, rise) * 0.5
      )
        continue;
      seen.add(n);
      reach.add(n);
      if (supports.has(n) || solid(level, { x: p.x, y: p.y + 1 })) queue.push(p);
      frontier.push(
        { x: p.x - 1, y: p.y },
        { x: p.x + 1, y: p.y },
        { x: p.x, y: p.y - 1 },
        { x: p.x, y: p.y + 1 }
      );
    }
    for (const r of level.rules) {
      const door = level.entities.find((e) => e.id === r.door && e.kind === 'door');
      if (!door || !doors.has(index(door))) continue;
      if (
        r.trigger === 'plate'
          ? level.entities.some((e) => e.id === r.source && canTouch(e))
          : lanterns.filter(canTouch).length >= r.count
      ) {
        doors.delete(index(door));
        closed.clear();
        queue.push(start);
      }
    }
  }
  return level.entities.filter((e) => !canTouch(e) && e.kind !== 'platform');
}

export function problems(data: unknown): string[] {
  if (!isProject(data))
    return ['Open a Lantern v1 project with valid settings, objects and supported rules.'];
  const result: string[] = [];
  if (!integer(data.jump, 8, 16)) result.push('Set jump strength between 8 and 16.');
  if (!integer(data.seed, 0, 4294967295))
    result.push('Choose an integer seed from 0 to 4294967295.');
  const c = data.challenge;
  if (!data.levels.some((l) => l.id === c.level))
    result.push('Choose an existing room for the challenge.');
  if (!/^[a-z0-9]+(-[a-z0-9]+)*$/.test(c.slug))
    result.push('Use lowercase letters, numbers and single hyphens in the slug.');
  if (!c.objective.trim()) result.push('Write the challenge objective.');
  if (!integer(c.seconds, 5, 120)) result.push('Set a challenge time of 5 to 120 seconds.');
  for (const l of data.levels) {
    const issue = (message: string) => result.push((l.name || l.id) + ' · ' + message);
    if (!l.name.trim()) issue('Name this room.');
    const of = (kind: Kind) => l.entities.filter((e) => e.kind === kind);
    for (const k of ['spawn', 'exit'] as const)
      if (of(k).length !== 1) issue('Place exactly one ' + k + '.');
    for (const e of l.entities) {
      if (solid(l, e) || l.entities.some((other) => e !== other && same(e, other)))
        issue('Clear the cell for ' + e.id + '.');
      if (e.to && (solid(l, e.to) || same(e, e.to)))
        issue('Draw a route to a different empty cell for ' + e.id + '.');
      if (e.kind === 'door' && !l.rules.some((r) => r.door === e.id))
        issue('Link a rule to ' + e.id + '.');
    }
    for (const r of l.rules) {
      if (!of('door').some((e) => e.id === r.door)) issue('Choose a door for ' + r.id + '.');
      if (r.trigger === 'plate' && !of('plate').some((e) => e.id === r.source))
        issue('Choose a plate for ' + r.id + '.');
      if (!integer(r.count, 1, r.trigger === 'plate' ? 1 : Math.min(9, of('lantern').length)))
        issue('Check the count and available lanterns for ' + r.id + '.');
      if (!integer(r.seconds, 0, 60)) issue('Set ' + r.id + ' to 0–60 seconds.');
    }
    if (unreachable(l, data.jump).some((e) => e.kind === 'exit'))
      issue('The exit is unreachable. Add a ledge or move the trigger.');
  }
  return result;
}
