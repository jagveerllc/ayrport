import { describe, expect, it } from 'vitest';
import { challenge, isProject, problems, starter, unreachable } from './lantern';

describe('Lantern v1 authoring constraints', () => {
  it('clones only the selected level and follows the ID on reorder', () => {
    const p = starter();
    p.levels.reverse();
    const slice = challenge(p);
    expect(slice.levels).toEqual([p.levels[1]]);
    expect(problems(slice)).toEqual([]);
    slice.levels[0].entities[0].x++;
    expect(p.levels[1].entities[0].x).toBe(1);
    p.levels.pop();
    expect(isProject(p)).toBe(true);
    expect(problems(p).join()).toContain('existing room');
    expect(() => challenge(p)).toThrow();
  });
  it('keeps a broken link editable and rejects unsupported rule language', () => {
    const p = starter();
    const r = p.levels[0].rules[0];
    r.source = 'missing';
    expect(isProject(p)).toBe(true);
    expect(problems(p).join()).toContain('Choose a plate');
    r.source = 'plate';
    expect(problems(p)).toEqual([]);
    Object.assign(r, { repeat: 100 });
    expect(isProject(p)).toBe(false);
  });
  it('flags enclosed exits and impossible vertical jumps, then accepts a repaired path', () => {
    const p = starter();
    const room = p.levels[0];
    const exit = room.entities.find((e) => e.kind === 'exit')!;
    exit.y = 0;
    room.tiles[1] = '.................###';
    room.tiles[0] = '.................#.#';
    expect(unreachable(room, p.jump)).toContain(exit);
    room.tiles.fill('.'.repeat(20), 0, 9);
    room.entities = room.entities.filter((e) => e.kind !== 'platform');
    Object.assign(
      room.entities.find((e) => e.kind === 'plate')!,
      { y: 8 }
    );
    expect(problems(p).join()).toContain('unreachable');
    exit.y = 8;
    expect(problems(p)).toEqual([]);
  });
  it('does not assume a door can open when the plate is behind it', () => {
    const p = starter();
    const room = p.levels[0];
    Object.assign(
      room.entities.find((e) => e.kind === 'plate')!,
      { x: 16, y: 8 }
    );
    room.tiles.fill('..............#.....', 0, 4);
    expect(problems(p).join()).toContain('unreachable');
    room.entities.find((e) => e.kind === 'plate')!.x = 4;
    expect(problems(p)).toEqual([]);
  });
});
