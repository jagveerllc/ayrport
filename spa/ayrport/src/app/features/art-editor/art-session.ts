import { Injectable, computed, signal } from '@angular/core';
import {
  type ImageSources,
  originalBytes,
  checkImages,
  pixelCount,
  stored,
  bitmap,
  readOriginal,
  readProject,
} from './art-files';
import {
  type Artwork,
  type Content,
  type Layer,
  type Point,
  type Original,
  blank,
  check,
  edit,
  id,
  layer,
  maxProjectBytes,
  pose,
  proposed,
  sample,
  selectedEdits,
  validate,
} from './art-project';
import { orbit, tide } from './art-templates';

type State = { doc: Artwork; ids: string[]; at: number };
type Command = 'up' | 'down' | 'copy' | 'delete' | 'group' | 'ungroup' | 'key' | 'unkey';

/** One undo entry per gesture or accepted proposal. Image bytes and paths are shared, never cloned. */
@Injectable()
export class ArtSession {
  private readonly state = signal<State>({ doc: tide(), ids: [], at: 0 });
  private readonly past = signal<State[]>([]);
  private readonly future = signal<State[]>([]);
  readonly doc = computed(() => this.state().doc);
  readonly originalIds = computed(() => this.doc().images.map((image) => image.id));
  readonly at = computed(() => this.state().at);
  readonly ids = computed(() => this.state().ids);
  readonly layers = computed(() => this.doc().layers.map((l) => sample(l, this.at())));
  readonly selected = computed(() => this.layers().filter((l) => this.ids().includes(l.id)));
  readonly active = computed(() => this.selected().find((l) => l.id === this.ids().at(-1)));
  readonly selection = computed(() => selectedEdits(this.doc(), this.ids(), this.at()));
  readonly canUndo = computed(() => this.past().length > 0);
  readonly canRedo = computed(() => this.future().length > 0);
  readonly error = signal('');
  readonly playing = signal(false);
  readonly drawing = signal(false);
  private readonly points = signal<Point[]>([]);
  readonly path = this.points.asReadonly();
  private revision = 0;
  onChange: (kind: 'project' | 'path') => void = () => {};

  guard(run: () => void) {
    this.error.set('');
    try {
      run();
    } catch (e) {
      this.fail(e);
    }
  }

  fail(err: unknown) {
    this.error.set(err instanceof Error ? err.message : 'Could not update the artwork.');
  }

  private restore(state: State) {
    this.revision++;
    this.playing.set(false);
    this.drawing.set(false);
    this.points.set([]);
    this.error.set('');
    this.state.set(state);
    this.onChange('project');
  }

  /** A project has its own save destination. History must never cross that boundary. */
  private replace(doc: Artwork) {
    this.past.set([]);
    this.future.set([]);
    this.restore({ doc, at: 0, ids: [] });
  }

  reset() {
    this.replace(blank());
  }

  async open(file: File, sources?: ImageSources) {
    const version = this.revision;
    const doc = await readProject(file, sources);
    this.assertCurrent(version);
    this.replace(doc);
  }

  originalBytes(id: string) {
    const image = this.doc().images.find((original) => original.id === id);
    check(image, 'This image is no longer in the artwork.');
    return originalBytes(image);
  }

  async picture(file: File, credit: string) {
    const version = this.revision;
    const original = await readOriginal(file, credit);
    this.assertCurrent(version);
    const doc = this.doc();
    const images = [...doc.images, original];
    checkImages(images);
    const image = bitmap(original);
    const scale = Math.min(doc.width / image.width, doc.height / image.height);
    const w = Math.max(1, image.width * scale),
      h = Math.max(1, image.height * scale);
    const l = layer(
      file.name.slice(0, 100),
      {
        kind: 'image',
        original: original.id,
        crop: { left: 0, top: 0, right: 0, bottom: 0 },
        brightness: 100,
        contrast: 100,
        saturation: 100,
      },
      (doc.width - w) / 2,
      (doc.height - h) / 2,
      w,
      h
    );
    this.commit({ ...doc, images, credit: doc.credit || credit, layers: [...doc.layers, l] }, [
      l.id,
    ]);
    return original.id;
  }

  private assertCurrent(version: number) {
    check(
      this.revision === version,
      'The artwork changed while opening this file. Open it again to continue.'
    );
  }

  private commit(doc: Artwork, ids = this.ids(), at = this.at()) {
    validate(doc);
    // Most edits need no re-encoding, even with a photo. The worst-case metadata is bounded by the schema.
    if (doc.images.reduce((n, img) => n + img.bytes.length, 0) > maxProjectBytes - 4 * 1024 * 1024)
      stored(doc);
    const history = [...this.past(), this.state()].slice(-50);
    const kept = new Set<Original>(doc.images);
    for (let i = history.length - 1; i >= 0; i--) {
      for (const image of history[i].doc.images) kept.add(image);
      if (
        pixelCount([...kept]) > 60_000_000 ||
        [...kept].reduce((sum, l) => sum + l.bytes.length, 0) > 64 * 1024 * 1024
      ) {
        history.splice(0, i + 1);
        break;
      }
    }
    this.past.set(history);
    this.future.set([]);
    this.restore({ doc, ids, at });
  }

  undo(redo = false) {
    const [source, target] = redo ? [this.future, this.past] : [this.past, this.future];
    const state = source().at(-1);
    if (!state) return;
    source.update((s) => s.slice(0, -1));
    target.update((s) => [...s, this.state()]);
    this.restore(state);
  }

  template(name: string) {
    this.replace(
      name === 'orbit'
        ? orbit()
        : name === 'tide'
          ? tide()
          : blank(this.doc().width, this.doc().height)
    );
  }

  set(patch: Partial<Artwork>) {
    this.guard(() => this.commit({ ...this.doc(), ...patch }));
  }

  proposals(edits: unknown) {
    this.commit(proposed(this.doc(), this.ids(), this.at(), edits));
  }

  select(item?: Layer, extend = false) {
    this.playing.set(false);
    let ids: string[] = [];
    if (item) {
      const peers = item.group
        ? this.layers()
            .filter((l) => l.group === item.group)
            .map((l) => l.id)
        : [item.id];
      const others = this.ids().filter((id) => !peers.includes(id));
      ids =
        extend && this.ids().includes(item.id)
          ? others
          : [...(extend ? others : []), ...peers.filter((id) => id !== item.id), item.id];
    }
    this.state.update((s) => ({ ...s, ids }));
  }

  seek(at: number) {
    this.state.update((s) => ({ ...s, at: Math.max(0, Math.min(1000, Math.round(at))) }));
  }

  add(kind: 'text' | 'rectangle' | 'ellipse') {
    const { width, height } = this.doc();
    const size = Math.max(1, Math.min(width, height) * 0.4);
    const w = kind === 'text' ? Math.max(1, width * 0.66) : size;
    const h = kind === 'text' ? Math.max(1, height * 0.14) : size;
    const c: Content =
      kind === 'text' ? { kind, text: 'Your text', font: 'sans-serif', bold: true } : { kind };
    this.append(
      layer(
        kind[0].toUpperCase() + kind.slice(1),
        c,
        (width - w) / 2,
        (height - h) / 2,
        w,
        h,
        kind === 'text' ? '#ffffff' : '#f86e4f'
      )
    );
  }

  pen(enabled: boolean) {
    this.drawing.set(enabled);
    this.playing.set(false);
    if (this.path().length) this.setPath([]);
    this.select();
  }

  addPoint(point: Point) {
    if (this.path().length >= 512) this.error.set('Finish this path before adding more points.');
    else this.setPath([...this.path(), point]);
  }

  removePoint() {
    if (this.path().length) this.setPath(this.path().slice(0, -1));
  }

  private setPath(points: Point[]) {
    this.points.set(points);
    this.revision++;
    this.onChange('path');
  }

  finish(closed: boolean) {
    const points = this.path();
    if (points.length < 2) return;
    const xs = points.map((p) => p.x),
      ys = points.map((p) => p.y);
    const x = Math.min(...xs),
      y = Math.min(...ys);
    const w = Math.max(1, Math.max(...xs) - x),
      h = Math.max(1, Math.max(...ys) - y);
    this.append(
      layer(
        'Pen path',
        {
          kind: 'path',
          closed,
          line: 8,
          points: points.map((p) => ({ x: (p.x - x) / w, y: (p.y - y) / h })),
        },
        x,
        y,
        w,
        h,
        '#ffeec5'
      )
    );
  }

  private append(l: Layer) {
    this.guard(() => this.commit({ ...this.doc(), layers: [...this.doc().layers, l] }, [l.id]));
  }

  patch(change: Partial<Layer>, target = this.active()) {
    if (!target) return;
    this.guard(() =>
      this.setLayers(
        this.doc().layers.map((l) => (l.id === target.id ? edit(l, change, this.at()) : l))
      )
    );
  }

  move(delta: Point, source = this.doc()) {
    return {
      ...source,
      layers: source.layers.map((l) => {
        if (!this.ids().includes(l.id)) return l;
        const { x, y } = sample(l, this.at());
        return edit(l, { x: x + delta.x, y: y + delta.y }, this.at());
      }),
    };
  }

  nudge(x: number, y: number) {
    if (this.selected().length) this.guard(() => this.commit(this.move({ x, y })));
  }

  align(axis: 'x' | 'y', edge: number) {
    const side = axis === 'x' ? 'width' : 'height';
    const start = Math.min(...this.selected().map((l) => l[axis]));
    const end = Math.max(...this.selected().map((l) => l[axis] + l[side]));
    const shift = (this.doc()[side] - (end - start)) * edge - start;
    this.nudge(axis === 'x' ? shift : 0, axis === 'y' ? shift : 0);
  }

  command(action: Command) {
    this.guard(() => {
      const targets = this.ids();
      if (!targets.length) return;
      const selected = (l: Layer) => targets.includes(l.id);
      const layers = this.doc().layers;
      const rest = layers.filter((l) => !selected(l)),
        chosen = layers.filter(selected);
      const group = id();
      switch (action) {
        case 'up':
        case 'down': {
          const next = layers.slice();
          const step = action === 'up' ? 1 : -1;
          for (
            let i = step > 0 ? next.length - 2 : 1;
            i >= 0 && i + step < next.length && i + step >= 0;
            i -= step
          ) {
            if (selected(next[i]) && !selected(next[i + step]))
              [next[i], next[i + step]] = [next[i + step], next[i]];
          }
          this.setLayers(next);
          break;
        }
        case 'copy': {
          const copies = chosen.map((l) => ({
            ...l,
            id: id(),
            name: (l.name + ' copy').slice(0, 100),
            group: l.group ? group : '',
            x: l.x + 12,
            y: l.y + 12,
            keys: l.keys.map((k) => ({ ...k, x: k.x + 12, y: k.y + 12 })),
          }));
          this.setLayers(
            [...layers, ...copies],
            copies.map((l) => l.id)
          );
          break;
        }
        case 'delete':
          this.setLayers(rest, []);
          break;
        case 'group':
        case 'ungroup':
          this.setLayers(
            layers.map((l) => (selected(l) ? { ...l, group: action === 'group' ? group : '' } : l))
          );
          break;
        case 'key':
        case 'unkey':
          if (!this.at()) return;
          this.setLayers(
            layers.map((l) =>
              !selected(l)
                ? l
                : action === 'key'
                  ? edit(l, pose(sample(l, this.at())), this.at())
                  : { ...l, keys: l.keys.filter((k) => k.at !== this.at()) }
            )
          );
          break;
      }
    });
  }

  private setLayers(layers: Layer[], ids = this.ids()) {
    const doc = this.doc();
    const used = new Set(layers.map((l) => (l.content.kind === 'image' ? l.content.original : '')));
    this.commit({ ...doc, layers, images: doc.images.filter((i) => used.has(i.id)) }, ids);
  }
}
