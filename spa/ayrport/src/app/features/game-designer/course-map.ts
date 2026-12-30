import { Component, computed, input, output } from '@angular/core';
import { unreachable, type Level, type Marker, type Point } from './ember';

export type Selection = Marker | Point;
export interface Move {
  item: Selection;
  x: number;
  z: number;
}

const symbol = { checkpoint: 'C', pickup: '◆', hazard: '×', gate: 'G' };
const clamp = (n: number, min: number, max: number) => Math.min(max, Math.max(min, n));

// Bound the drawing even while the author is repairing an invalid imported course.
export function plot(level: Level, bends: boolean) {
  const finish = clamp(level.points.at(-1)!.z, 80, 1000);
  const y = (z: number) => 24 + (clamp(z, 0, finish) * 372) / finish;
  const x = (lateral: number) => 170 + clamp(lateral, -24, 24) * 5;
  const centre = (z: number) => {
    const i = level.points.findIndex((p) => p.z >= z);
    if (i < 0) return x(level.points.at(-1)!.x);
    if (i === 0) return x(level.points[0].x);
    const a = level.points[i - 1],
      b = level.points[i];
    const t = (z - a.z) / Math.max(1, b.z - a.z);
    return x(a.x + (b.x - a.x) * t * t * (3 - 2 * t));
  };
  const line = (start: number, end: number) =>
    Array.from({ length: 161 }, (_, i) => {
      const z = start + (i / 160) * (end - start);
      return centre(z) + ',' + y(z);
    }).join(' ');
  const fork = level.fork;
  const missed = new Set(unreachable(level));
  let gate = 0;
  const markers = level.markers.map((item) => {
    const inside = fork && item.z >= fork.start && item.z <= fork.end;
    const bad =
      missed.has(item) ||
      (inside && (item.kind === 'gate' || Math.abs(item.x) * 2 < item.width + 2 * item.swing));
    const label = item.kind === 'gate' ? 'G' + ++gate : symbol[item.kind];
    return {
      item,
      label: bad ? '!' + label : label,
      x: centre(item.z) + clamp(item.x, -40, 40) / 2,
      y: y(item.z),
      width: clamp(item.width, 1, 80) / 2,
      swing: clamp(item.swing, 0, 40) / 2,
    };
  });
  const points = level.points.map((item, i) => ({
    item,
    label: '' + (i + 1),
    x: x(item.x),
    y: y(item.z),
  }));
  return {
    line: line(0, finish),
    split: fork && line(fork.start, fork.end),
    markers,
    stops: bends ? points : markers,
  };
}

@Component({
  selector: 'app-course-map',
  templateUrl: './course-map.html',
  styleUrl: './course-map.css',
})
export class CourseMap {
  readonly level = input.required<Level>();
  readonly bends = input.required<boolean>();
  readonly selected = input<Selection>();
  readonly select = output<Selection>();
  readonly move = output<Move>();
  protected readonly chart = computed(() => plot(this.level(), this.bends()));

  protected nudge(event: KeyboardEvent, item: Selection) {
    if (event.altKey || event.ctrlKey || event.metaKey) return;
    const dx = Number(event.key === 'ArrowRight') - Number(event.key === 'ArrowLeft');
    const dz = Number(event.key === 'ArrowDown') - Number(event.key === 'ArrowUp');
    if (!dx && !dz) return;
    event.preventDefault();
    const step = event.shiftKey ? 5 : 1;
    this.move.emit({ item, x: item.x + dx * step, z: item.z + dz * step });
  }
}
