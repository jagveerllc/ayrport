import { Component, inject } from '@angular/core';
import { ArtNumber } from './art-number';
import { type Content, type Layer } from './art-project';
import { ArtSession } from './art-session';

@Component({
  selector: 'app-art-inspector',
  imports: [ArtNumber],
  templateUrl: './art-inspector.html',
  styleUrl: './art-controls.css',
})
export class ArtInspector {
  readonly s = inject(ArtSession);
  readonly geometry = [
    ['x', 'X'],
    ['y', 'Y'],
    ['width', 'Width'],
    ['height', 'Height'],
    ['rotation', 'Degrees'],
    ['opacity', 'Opacity %'],
  ] as const;
  readonly adjustments = [
    ['brightness', 'Brightness %'],
    ['contrast', 'Contrast %'],
    ['saturation', 'Saturation %'],
  ] as const;
  readonly trims = ['left', 'right', 'top', 'bottom'] as const;
  readonly alignments = [
    ['x', 0, 'Left'],
    ['x', 0.5, 'Center'],
    ['x', 1, 'Right'],
    ['y', 0, 'Top'],
    ['y', 0.5, 'Middle'],
    ['y', 1, 'Bottom'],
  ] as const;

  geometryChange(key: string, value: number) {
    this.s.patch({ [key]: key === 'opacity' ? value / 100 : value });
  }

  content(c: Content, key: string, value: unknown) {
    this.s.patch({ content: { ...c, [key]: value } });
  }

  crop(c: Extract<Content, { kind: 'image' }>, key: string, value: number) {
    this.s.patch({ content: { ...c, crop: { ...c.crop, [key]: value } } });
  }

  attribution(c: Extract<Content, { kind: 'image' }>) {
    return this.s.doc().images.find((i) => i.id === c.original)?.credit;
  }

  mask(value: string) {
    this.s.patch({ mask: value as Layer['mask'] });
  }
}
