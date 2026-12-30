import * as ember from './ember';
import * as lantern from './lantern';

export type GameProject = lantern.LanternProject | ember.EmberProject;
export type Mode = 'free' | 'full' | 'standalone';

export interface TestStart {
  level?: string;
  spawn?: lantern.Point;
  challenge?: boolean;
}

export function isProject(data: unknown): data is GameProject {
  return lantern.isProject(data) || ember.isProject(data);
}

export function problems(data: unknown): string[] {
  if (!isProject(data)) return ['Choose a supported game project.'];
  return data.kit === 'ember-v1' ? ember.problems(data) : lantern.problems(data);
}

export function challenge(project: GameProject): GameProject {
  return project.kit === 'ember-v1' ? ember.challenge(project) : lantern.challenge(project);
}

export function starter(kit: GameProject['kit']): GameProject {
  return kit === 'ember-v1' ? ember.starter() : lantern.starter();
}

export function nextId(items: { id: string }[], prefix: string) {
  let n = 1;
  while (items.some((item) => item.id === prefix + '-' + n)) n++;
  return prefix + '-' + n;
}

export type Arrangement = 'duplicate' | 'delete' | 1 | -1;

/** Keep the challenge linked by id as the full game's progression changes. */
export function arrange<T extends { id: string; name: string }>(
  current: T,
  source: T[],
  challengeId: string,
  action: Arrangement
) {
  const levels = [...source];
  const at = levels.indexOf(current);
  let id = current.id;
  if (action === 'duplicate') {
    if (levels.length >= 8) return;
    id = nextId(levels, 'points' in current ? 'course' : 'room');
    levels.splice(at + 1, 0, {
      ...structuredClone(current),
      id,
      name: current.name.slice(0, 33) + ' · Copy',
    });
  } else if (action === 'delete') {
    if (levels.length === 1 || challengeId === id) return;
    levels.splice(at, 1);
    id = levels[Math.min(at, levels.length - 1)].id;
  } else {
    if (!levels[at + action]) return;
    levels.splice(at, 1);
    levels.splice(at + action, 0, current);
  }
  return { levels, id };
}
