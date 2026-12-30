import { Component, computed, input, model, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Icon } from '@/shared/components/icon';
import { CourseMap, type Move, type Selection } from './course-map';
import { CourseNumber } from './course-number';
import type { EmberProject, Fork, Kind, Level, Marker, Point } from './ember';
import { arrange, nextId, type Arrangement, type TestStart } from './project';

const byDistance = (a: Marker, b: Marker) => a.z - b.z;

@Component({
  selector: 'app-ember-editor',
  imports: [FormsModule, Icon, CourseMap, CourseNumber],
  templateUrl: './ember-editor.html',
})
export class EmberEditor {
  readonly project = input.required<EmberProject>();
  readonly blocked = input(false);
  readonly lowDetail = model(false);
  readonly changed = output<EmberProject>();
  readonly test = output<TestStart>();
  protected readonly kinds: Kind[] = ['gate', 'checkpoint', 'hazard', 'pickup'];
  protected readonly bends = signal(false);
  private readonly stage = signal('');
  private readonly selected = signal('');
  protected readonly level = computed(
    () => this.project().levels.find((l) => l.id === this.stage()) ?? this.project().levels[0]
  );
  protected readonly index = computed(() => this.project().levels.indexOf(this.level()));
  protected readonly finish = computed(() => this.level().points.at(-1)!.z);
  protected readonly marker = computed(() => {
    const markers = this.level().markers;
    return markers.find((m) => m.id === this.selected()) ?? markers[0];
  });
  protected readonly point = computed(() => {
    const points = this.level().points;
    return points.find((p) => p.id === this.selected()) ?? points[0];
  });
  protected readonly selection = computed(() => (this.bends() ? this.point() : this.marker()));
  protected readonly recovery = computed(() =>
    this.level()
      .markers.filter((m) => m.kind === 'checkpoint')
      .map((m) => m.z + ' m')
      .join(', ')
  );

  protected choose(id: string) {
    this.stage.set(id);
    this.selected.set('');
  }

  protected arrange(action: Arrangement) {
    const project = this.project();
    const next = arrange(this.level(), project.levels, project.challenge.level, action);
    if (!next) return;
    this.choose(next.id);
    this.changed.emit({ ...project, levels: next.levels });
  }

  protected edit(fields: Partial<Level>) {
    const project = this.project();
    const levels = project.levels.map((l) => (l === this.level() ? { ...l, ...fields } : l));
    this.changed.emit({ ...project, levels });
  }

  protected fork(fields: Partial<Fork>) {
    const start = Math.floor(this.finish() / 3);
    this.edit({
      fork: {
        start,
        end: Math.max(start + 40, 2 * start),
        rise: 3,
        ...this.level().fork,
        ...fields,
      },
    });
  }

  protected select(item: Selection) {
    this.selected.set(item.id);
  }

  protected move({ item, x, z }: Move) {
    if ('kind' in item) this.updateMarker(item, { x, z });
    else this.updatePoint(item, { x, z });
  }

  protected updateMarker(item: Marker, fields: Partial<Marker>) {
    this.select(item);
    const markers = this.level().markers.map((m) => (m === item ? { ...m, ...fields } : m));
    this.edit({ markers: markers.sort(byDistance) });
  }

  protected updatePoint(item: Point, fields: Partial<Point>) {
    this.select(item);
    this.edit({ points: this.level().points.map((p) => (p === item ? { ...p, ...fields } : p)) });
  }

  protected addMarker(kind: Kind) {
    const { markers, fork } = this.level();
    if (markers.length >= 48) return;
    // Start in the largest gap to leave room for steering.
    const edges = [0, ...markers.map((m) => m.z), this.finish()];
    let gap = 0,
      z = 5;
    for (let i = 1; i < edges.length; i++) {
      const width = edges[i] - edges[i - 1];
      if (width <= gap) continue;
      gap = width;
      z = Math.round(edges[i - 1] + width / 2);
    }
    const x = fork && z >= fork.start && z <= fork.end ? 20 : 0;
    const marker: Marker = {
      id: nextId(markers, kind),
      kind,
      z,
      x,
      width: kind === 'gate' ? 40 : 20,
      swing: 0,
      period: 180,
    };
    this.select(marker);
    this.edit({ markers: [...markers, marker].sort(byDistance) });
  }

  protected addBend() {
    const points = [...this.level().points];
    if (points.length >= 32) return;
    const i = Math.min(points.indexOf(this.point()), points.length - 2);
    const a = points[i],
      b = points[i + 1];
    const middle = (axis: 'x' | 'y' | 'z') => Math.round((a[axis] + b[axis]) / 2);
    const point: Point = {
      id: nextId(points, 'bend'),
      x: middle('x'),
      y: middle('y'),
      z: middle('z'),
    };
    points.splice(i + 1, 0, point);
    this.select(point);
    this.edit({ points });
  }

  protected remove() {
    const { points, markers } = this.level();
    if (this.bends()) {
      if (points.length <= 2) return;
      this.edit({ points: points.filter((p) => p !== this.point()) });
    } else this.edit({ markers: markers.filter((m) => m !== this.marker()) });
    this.selected.set('');
  }
}
