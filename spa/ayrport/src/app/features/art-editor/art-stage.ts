import { Component, type ElementRef, effect, inject, signal, viewChild } from '@angular/core';
import { type Artwork, type Point, edit, sample } from './art-project';
import { handles, hitTest, render } from './art-render';
import { corner, sizeFrom } from './art-resize';
import { ArtSession } from './art-session';

interface Drag {
  pointer: number;
  start: Point;
  doc: Artwork;
  delta?: Point;
  corner?: Point;
  size?: ReturnType<typeof sizeFrom>;
  guideX?: number;
  guideY?: number;
}

@Component({
  selector: 'app-art-stage',
  template: `
    <div class="worktop">
      <canvas
        #board
        tabindex="0"
        role="img"
        [attr.aria-label]="
          s.doc().alt ||
          'Artwork canvas. Use the layer list to select objects and the arrow keys to move them.'
        "
        [class.pen]="s.drawing()"
        (pointerdown)="begin($event)"
        (pointermove)="move($event)"
        (pointerup)="finish($event)"
        (pointercancel)="drag.set(null)"
        (lostpointercapture)="drag.set(null)"
      >
      </canvas>
    </div>
  `,
  styles: `
    :host {
      display: block;
      min-width: 0;
    }
    .worktop {
      display: grid;
      place-items: center;
      padding: clamp(0.75rem, 3cqw, 2.5rem);
      background-color: var(--color-surface);
      background-image: radial-gradient(var(--color-line-strong) 0.6px, transparent 0.7px);
      background-size: 14px 14px;
      border-radius: 1rem;
      min-height: clamp(12rem, 34cqw, 28rem);
    }
    canvas {
      width: auto;
      height: auto;
      max-width: 100%;
      max-height: min(56dvh, 38rem);
      background: repeating-conic-gradient(#e2e2e5 0 25%, white 0 50%) 50% / 18px 18px;
      box-shadow: 0 0.5rem 1rem #0003;
      touch-action: none;
      cursor: move;
    }
    canvas.pen {
      cursor: crosshair;
    }
    canvas:focus-visible {
      outline: 3px solid var(--accent-fg);
      outline-offset: 4px;
    }
  `,
})
export class ArtStage {
  readonly s = inject(ArtSession);
  readonly drag = signal<Drag | null>(null);
  private readonly board = viewChild.required<ElementRef<HTMLCanvasElement>>('board');
  private readonly extent = signal(0);
  private ctx?: CanvasRenderingContext2D;

  constructor() {
    effect((dispose) => {
      const canvas = this.board().nativeElement;
      if (typeof ResizeObserver === 'undefined') return;
      const observer = new ResizeObserver(() => this.extent.set(canvas.clientWidth));
      observer.observe(canvas);
      dispose(() => observer.disconnect());
    });
    effect(() => {
      const canvas = this.board().nativeElement;
      if (typeof CanvasRenderingContext2D === 'undefined') return;
      const ctx = (this.ctx = canvas.getContext('2d')!);
      const drag = this.drag();
      let doc = this.s.doc();
      if (drag && drag.doc === doc) {
        const size = drag.size;
        if (size)
          doc = {
            ...doc,
            layers: doc.layers.map((l) =>
              l.id === this.s.active()?.id ? edit(l, size, this.s.at()) : l
            ),
          };
        else if (drag.delta) doc = this.s.move(drag.delta);
      }
      const ratio = Math.min(2000 / Math.max(doc.width, doc.height), 8);
      const w = Math.max(1, Math.round(doc.width * ratio)),
        h = Math.max(1, Math.round(doc.height * ratio));
      if (canvas.width !== w || canvas.height !== h) {
        canvas.width = w;
        canvas.height = h;
        canvas.style.aspectRatio = doc.width + '/' + doc.height;
      }
      const unit = doc.width / (this.extent() || w);
      ctx.setTransform(w / doc.width, 0, 0, h / doc.height, 0, 0);
      render(ctx, doc, this.s.at());
      if (this.s.playing()) return;
      for (const item of doc.layers) {
        if (!item.hidden && this.s.ids().includes(item.id))
          handles(ctx, sample(item, this.s.at()), unit, this.s.ids().length === 1);
      }
      ctx.strokeStyle = '#02efed';
      ctx.lineWidth = unit;
      if (drag?.guideX != null) ctx.strokeRect(drag.guideX, 0, 0, doc.height);
      if (drag?.guideY != null) ctx.strokeRect(0, drag.guideY, doc.width, 0);
      if (this.s.drawing()) {
        const path = this.s.path();
        ctx.beginPath();
        for (const p of path) ctx.lineTo(p.x, p.y);
        ctx.lineWidth = 2 * unit;
        ctx.stroke();
        ctx.fillStyle = '#02efed';
        for (const p of path) ctx.fillRect(p.x - 3 * unit, p.y - 3 * unit, 6 * unit, 6 * unit);
      }
    });
    effect((dispose) => {
      if (!this.s.playing()) return;
      const duration = this.s.doc().duration;
      let origin: number | undefined;
      let request: number;
      const loop = (stamp: number) => {
        origin ??= stamp - this.s.at() * duration;
        this.s.seek(((stamp - origin) / duration) % 1000);
        request = requestAnimationFrame(loop);
      };
      request = requestAnimationFrame(loop);
      dispose(() => cancelAnimationFrame(request));
    });
  }

  private position(e: PointerEvent) {
    const bounds = this.board().nativeElement.getBoundingClientRect();
    return {
      x: ((e.clientX - bounds.left) * this.s.doc().width) / bounds.width,
      y: ((e.clientY - bounds.top) * this.s.doc().height) / bounds.height,
    };
  }

  begin(e: PointerEvent) {
    if (!this.ctx || !e.isPrimary || e.button !== 0) return;
    const p = this.position(e);
    if (this.s.drawing()) {
      if (this.s.path().length < 512) this.s.path.update((points) => [...points, p]);
      else this.s.error.set('Finish this path before adding more points.');
      return;
    }
    this.s.playing.set(false);
    const canvas = this.board().nativeElement;
    const tolerance = (10 * this.s.doc().width) / canvas.clientWidth;
    const selected = this.s.active();
    if (selected && !selected.hidden && this.s.ids().length === 1 && !e.shiftKey) {
      const grip = corner(selected, p, tolerance * 0.72);
      if (grip) {
        this.drag.set({ pointer: e.pointerId, start: p, doc: this.s.doc(), corner: grip });
        canvas.setPointerCapture(e.pointerId);
        return;
      }
    }
    const item = [...this.s.layers()]
      .reverse()
      .find((l) => !l.hidden && hitTest(this.ctx!, l, p, tolerance));
    if (!item || e.shiftKey || !this.s.ids().includes(item.id)) this.s.select(item, e.shiftKey);
    if (!item || !this.s.ids().includes(item.id)) return;
    this.drag.set({ pointer: e.pointerId, start: p, doc: this.s.doc() });
    canvas.setPointerCapture(e.pointerId);
  }

  move(e: PointerEvent) {
    const d = this.drag();
    const active = this.s.active();
    if (!d || !active || e.pointerId !== d.pointer || d.doc !== this.s.doc()) return;
    const p = this.position(e);
    const delta = { x: p.x - d.start.x, y: p.y - d.start.y };
    if (d.corner) {
      this.drag.set({ ...d, size: sizeFrom(active, d.corner, delta, e.shiftKey) });
      return;
    }
    const threshold = (5 * d.doc.width) / this.board().nativeElement.clientWidth;
    const snap = (axis: 'x' | 'y') => {
      if (e.altKey) return;
      const side = axis === 'x' ? 'width' : 'height';
      const targets = [0, d.doc[side] / 2, d.doc[side]];
      for (const l of this.s.layers()) {
        if (!l.hidden && !this.s.ids().includes(l.id))
          targets.push(l[axis], l[axis] + l[side] / 2, l[axis] + l[side]);
      }
      for (const offset of [active[side] / 2, 0, active[side]]) {
        const value = active[axis] + delta[axis] + offset;
        const target = targets.find((n) => Math.abs(n - value) < threshold);
        if (target != null) {
          delta[axis] += target - value;
          return target;
        }
      }
      return;
    };
    this.drag.set({ ...d, delta, guideX: snap('x'), guideY: snap('y') });
  }

  finish(e: PointerEvent) {
    const d = this.drag();
    this.drag.set(null);
    if (!d || d.pointer !== e.pointerId || d.doc !== this.s.doc()) return;
    if (d.size) this.s.patch(d.size);
    else if (d.delta) this.s.nudge(d.delta.x, d.delta.y);
  }
}
