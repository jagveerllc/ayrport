import { arc } from './lantern';
import { starter, type GameProject } from './project';

export type Action = 'starter' | 'tune';
const labels = {
  jump: 'Jump strength · all rooms',
  timer: 'Door timer (s, 0 stays open)',
  grip: 'Grip',
  acceleration: 'Acceleration',
  assist: 'Steering assist',
  thumb: 'One-thumb controls',
  steady: 'Steady camera',
  bend: 'Bend (m)',
  gate: 'Gate centre (dm)',
  width: 'Gate width (dm)',
};
export interface Setting {
  field: keyof typeof labels;
  target?: string | null;
  value: number;
}
export interface Proposal {
  requestId: string;
  action: Action;
  kit: GameProject['kit'];
  edits: Setting[];
}

export const label = ({ field, target }: Setting) => labels[field] + (target ? ' · ' + target : '');
export const display = ({ field, value }: Setting) =>
  ['assist', 'thumb', 'steady'].includes(field) ? (value ? 'On (1)' : 'Off (0)') : String(value);

/** This projection is the entire reviewable context. Do not spread project objects into it. */
export function settings(data: GameProject, levelId: string): Setting[] {
  if (data.kit === 'lantern-v1') {
    const room = data.levels.find((l) => l.id === levelId)!;
    return [
      { field: 'jump', value: data.jump },
      ...room.rules.map((rule): Setting => ({
        field: 'timer',
        target: rule.id,
        value: rule.seconds,
      })),
    ];
  }
  const course = data.levels.find((l) => l.id === levelId)!;
  const fields: Setting[] = [
    { field: 'grip', value: course.grip },
    { field: 'acceleration', value: course.acceleration },
    { field: 'assist', value: Number(course.assist) },
    { field: 'thumb', value: Number(course.controls === 'one-thumb') },
    { field: 'steady', value: Number(course.camera === 'steady') },
  ];
  for (const p of course.points) fields.push({ field: 'bend', target: p.id, value: p.x });
  for (const m of course.markers) {
    if (m.kind !== 'gate') continue;
    fields.push(
      { field: 'gate', target: m.id, value: m.x },
      { field: 'width', target: m.id, value: m.width }
    );
  }
  return fields;
}

export function checkProposal(
  reply: Proposal,
  requestId: string,
  action: Action,
  before: GameProject,
  sent: Setting[]
) {
  if (reply.requestId !== requestId || reply.action !== action || !Array.isArray(reply.edits))
    throw new Error();
  if (action === 'starter') {
    if (!['lantern-v1', 'ember-v1'].includes(reply.kit) || reply.edits.length) throw new Error();
    return [];
  }
  if (reply.kit !== before.kit || !reply.edits.length || reply.edits.length > 16) throw new Error();
  const seen = new Set<Setting>();
  return reply.edits.map((edit) => {
    const old = sent.find(
      (s) => s.field === edit.field && (s.target ?? null) === (edit.target ?? null)
    );
    if (
      !old ||
      seen.has(old) ||
      !Number.isSafeInteger(edit.value) ||
      old.value === edit.value ||
      (['thumb', 'assist', 'steady'].includes(edit.field) && ![0, 1].includes(edit.value))
    )
      throw new Error();
    seen.add(old);
    return { old, next: { ...old, value: edit.value } };
  });
}

/** Resolve only verified commands, on a copy. The editor validator must pass for each new subset. */
export function proposedProject(
  before: GameProject,
  levelId: string,
  reply: Proposal,
  selected: Setting[]
): GameProject {
  if (reply.action === 'starter') return starter(reply.kit);
  const next = structuredClone(before);
  if (next.kit === 'lantern-v1') {
    const room = next.levels.find((l) => l.id === levelId)!;
    for (const edit of selected) {
      if (edit.field === 'jump') next.jump = edit.value;
      else room.rules.find((r) => r.id === edit.target)!.seconds = edit.value;
    }
    return next;
  }
  const level = next.levels.find((l) => l.id === levelId)!;
  for (const { field, target, value } of selected) {
    switch (field) {
      case 'grip':
      case 'acceleration':
        level[field] = value;
        break;
      case 'thumb':
        level.controls = value ? 'one-thumb' : 'buttons';
        break;
      case 'assist':
        level.assist = !!value;
        break;
      case 'steady':
        level.camera = value ? 'steady' : 'chase';
        break;
      case 'bend':
        level.points.find((p) => p.id === target)!.x = value;
        break;
      case 'gate':
      case 'width':
        level.markers.find((m) => m.id === target && m.kind === 'gate')![
          field === 'gate' ? 'x' : 'width'
        ] = value;
        break;
    }
  }
  return next;
}

/** Fixed scales keep the two sketches comparable. Playtest uses the actual kit simulation. */
export function sketch(project: GameProject, levelId: string) {
  if (project.kit === 'lantern-v1') {
    return {
      description: 'Lantern · 2D jump arc',
      line: arc(project.jump)
        .map((p) => [6 + p.x * 27, 149 + p.y * 25])
        .join(' '),
      gates: [],
    };
  }
  const course = project.levels.find((l) => l.id === levelId)!;
  const distance = (z: number) => 6 + (228 * z) / course.points.at(-1)!.z;
  const gates = course.markers
    .filter((m) => m.kind === 'gate')
    .map((m) => {
      const i = course.points.findIndex((p) => p.z >= m.z);
      const a = course.points[i - 1],
        b = course.points[i];
      const centre = a.x + ((b.x - a.x) * (m.z - a.z)) / (b.z - a.z);
      return { x: distance(m.z), y: 80 + 2.7 * (centre + m.x / 10), span: (m.width * 2.7) / 20 };
    });
  return {
    description: 'Ember · 3D bends and gates',
    line: course.points.map((p) => [distance(p.z), 80 + 2.7 * p.x]).join(' '),
    gates,
  };
}
