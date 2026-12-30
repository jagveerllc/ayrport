import { describe, expect, it } from 'vitest';
import { starter, challenge, isProject, problems, unreachable } from './ember';

describe('Ember v1 authoring', () => {
  it('selects a single independent course by ID', () => {
    const p = starter();
    p.levels.reverse();
    const demo = challenge(p);
    expect(demo.levels).toEqual([p.levels[2]]);
    expect(problems(demo)).toEqual([]);
    demo.levels[0].markers[0].x++;
    expect(p.levels[2].markers[0].x).toBe(0);
    p.levels.pop();
    expect(isProject(p)).toBe(true);
    expect(problems(p).join()).toContain('existing course');
    expect(() => challenge(p)).toThrow();
  });
  it('keeps a draft with unfinished geometry, rejecting unexpected data', () => {
    const p = starter();
    p.levels[1].points[2].x = 25;
    expect(isProject(p)).toBe(true);
    expect(problems(p).join()).toContain('bend-3');
    Object.assign(p.levels[1].points[2], { script: 'slide' });
    expect(isProject(p)).toBe(false);
  });
  it('reports an impossible shift between valid gates and accepts a wider one', () => {
    const p = starter(),
      l = p.levels[0];
    const a = l.markers[0],
      b = l.markers[2];
    Object.assign(a, { x: -32, width: 12 });
    Object.assign(b, { x: 24, width: 12, z: a.z + 6 });
    l.markers = [a, b];
    expect(unreachable(l)).toEqual([b]);
    expect(problems(p).join()).toContain('Unreachable gate gate-2');
    b.width = 30;
    expect(problems(p)).toEqual([]);
  });
  it('keeps mandatory gates out of a fork and motion paths on one branch', () => {
    const p = starter(),
      l = p.levels[1];
    l.markers[2].kind = 'gate';
    expect(problems(p).join()).toContain('Unreachable fork');
    l.markers[2].kind = 'pickup';
    l.markers[5].swing = 2;
    expect(problems(p).join()).toContain('rock-1');
    l.markers[5].swing = 1;
    expect(problems(p)).toEqual([]);
  });
});
