import { Component, computed, inject, input, output, signal } from '@angular/core';
import { ArtInspector } from './art-inspector';
import { ArtNumber } from './art-number';
import { ArtSession } from './art-session';
import { ArtStage } from './art-stage';
import { type LinkImage, stored } from './art-files';
import { type Artwork, check } from './art-project';
import { png } from './art-render';
import { vector, vectorIssue } from './art-svg';

export type { ArtEdit } from './art-project';
export interface ArtExport {
  width: number;
  height: number;
  file: File;
  poster?: File;
  alt: string;
  credit: string;
}

type Project = File | { name: string; template: string };

function filename(doc: Artwork) {
  return doc.name.replace(/[^\p{L}\p{N}_ -]+/gu, '').trim() || 'Artwork';
}

@Component({
  selector: 'app-art-editor',
  providers: [ArtSession],
  imports: [ArtNumber, ArtStage, ArtInspector],
  templateUrl: './art-editor.html',
  styleUrls: ['./art-controls.css', './art-editor.css'],
  host: { '(keydown)': 'shortcut($event)' },
})
export class ArtEditor {
  readonly s = inject(ArtSession);
  readonly dirty = input.required<boolean>();
  readonly pendingProject = signal<Project | null>(null);
  readonly changed = output<void>();
  readonly pathChanged = output<void>();
  readonly hasPath = computed(() => this.s.path().length > 0);
  readonly replaced = output<void>();
  readonly review = output<ArtExport>();
  readonly sourceName = computed(() => this.s.doc().name);
  readonly alt = computed(() => this.s.doc().alt);
  readonly credit = computed(() => this.s.doc().credit);
  readonly selection = this.s.selection;
  readonly originalIds = this.s.originalIds;
  readonly svgIssue = computed(() => vectorIssue(this.s.doc()));
  readonly topFirst = computed(() => [...this.s.doc().layers].reverse());
  readonly busy = signal(false);
  readonly hasKey = computed(() =>
    this.s.selected().some((l) => l.keys.some((k) => k.at === this.s.at()))
  );
  readonly marks = computed(() =>
    [...new Set(this.s.selected().flatMap((l) => l.keys.map((k) => k.at)))].sort((a, b) => a - b)
  );
  readonly seconds = computed(() => Math.round(this.s.doc().duration * this.s.at()) / 1000);
  readonly motion = computed(() => this.s.doc().layers.some((l) => !l.hidden && l.keys.length));
  readonly sizeWarning = computed(() => {
    const { width: w, height: h } = this.s.doc();
    if (Math.min(w, h) < 128) return 'Too small for a logo or raster gallery.';
    if (Math.max(w, h) < 320 || Math.min(w, h) < 180) return 'Too small for a raster gallery.';
    return '';
  });

  constructor() {
    this.s.onChange = (kind) => {
      this.pendingProject.set(null);
      if (kind === 'path') this.pathChanged.emit();
      else this.changed.emit();
    };
  }

  reset() {
    this.s.reset();
  }
  importProject(file: File, sources?: { image: LinkImage }) {
    return this.s.open(file, sources?.image);
  }
  projectFile(references?: Map<string, string>) {
    const doc = this.s.doc();
    return new File([stored(doc, references)], filename(doc) + '.ayr-art.json', {
      type: 'application/json',
    });
  }
  addImage(file: File, credit = ''): Promise<string> {
    return this.s.picture(file, credit);
  }
  currentPng() {
    this.s.playing.set(false);
    return png(this.s.doc(), this.s.at(), filename(this.s.doc()));
  }
  async currentMask() {
    this.s.playing.set(false);
    check(
      this.s.selected().some((l) => !l.hidden),
      'Select at least one visible layer for the mask.'
    );
    return png(this.s.doc(), this.s.at(), 'mask', this.s.ids());
  }
  async editInputs(): Promise<[File, File]> {
    this.s.playing.set(false);
    const doc = this.s.doc(),
      at = this.s.at(),
      ids = this.s.ids();
    const inputs = await Promise.all([this.currentPng(), this.currentMask()]);
    check(
      doc === this.s.doc() && at === this.s.at() && ids === this.s.ids() && !this.s.playing(),
      'The artwork, frame or selection changed. Prepare the inputs again.'
    );
    return inputs;
  }
  applyEdits(edits: unknown) {
    this.s.proposals(edits);
  }

  newProject(select: HTMLSelectElement) {
    const option = select.selectedOptions[0];
    select.value = '';
    if (option?.value) this.requestReplacement({ name: option.label, template: option.value });
  }

  choose(input: HTMLInputElement, project: boolean) {
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;
    if (project) return this.requestReplacement(file);
    return this.attempt(() => this.addImage(file));
  }

  private requestReplacement(project: Project) {
    if (this.busy()) return;
    this.pendingProject.set(project);
    if (this.dirty() || this.hasPath()) return;
    return this.confirmReplacement();
  }

  confirmReplacement() {
    const project = this.pendingProject();
    if (!project) return;
    return this.attempt(async () => {
      if ('template' in project) this.s.template(project.template);
      else await this.importProject(project);
      this.replaced.emit();
    });
  }

  private async attempt(action: () => Promise<unknown>) {
    if (this.busy()) return;
    this.pendingProject.set(null);
    this.busy.set(true);
    this.s.error.set('');
    try {
      await action();
    } catch (err) {
      this.s.fail(err);
    } finally {
      this.busy.set(false);
    }
  }

  save() {
    this.s.guard(() => {
      const file = this.projectFile();
      const a = document.createElement('a');
      a.href = URL.createObjectURL(file);
      a.download = file.name;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 30000);
    });
  }

  prepare(svg: boolean) {
    return this.attempt(async () => {
      this.s.playing.set(false);
      const doc = this.s.doc();
      check(
        doc.layers.some((l) => !l.hidden),
        'Add a visible layer before exporting.'
      );
      const file = svg
        ? new File([vector(doc)], filename(doc) + '.svg', { type: 'image/svg+xml' })
        : await this.currentPng();
      const poster =
        svg && this.motion() ? await png(doc, 0, filename(doc) + '-poster') : undefined;
      check(doc === this.s.doc(), 'The project changed. Review the new artwork again.');
      this.review.emit({
        file,
        poster,
        width: doc.width,
        height: doc.height,
        alt: doc.alt.trim(),
        credit: doc.credit.trim(),
      });
    });
  }

  seek(value: number) {
    this.s.playing.set(false);
    this.s.seek(value);
  }

  shortcut(event: KeyboardEvent) {
    if (
      event.target instanceof HTMLInputElement ||
      event.target instanceof HTMLTextAreaElement ||
      event.target instanceof HTMLSelectElement ||
      event.isComposing
    )
      return;
    const key = event.key.toLowerCase();
    if (event.ctrlKey || event.metaKey) {
      if (key === 'z') this.s.undo(event.shiftKey);
      else if (key === 'y') this.s.undo(true);
      else if (key === 'd') this.s.command('copy');
      else return;
    } else if (this.s.drawing()) {
      if (key === 'escape') this.s.pen(false);
      else if (key === 'backspace') this.s.removePoint();
      else if (key === 'enter' && event.target instanceof HTMLCanvasElement) this.s.finish(false);
      else return;
    } else if (key === 'escape') this.s.select();
    else if (this.s.ids().length) {
      const step = event.shiftKey ? 10 : 1;
      switch (key) {
        case 'delete':
        case 'backspace':
          this.s.command('delete');
          break;
        case 'arrowleft':
          this.s.nudge(-step, 0);
          break;
        case 'arrowright':
          this.s.nudge(step, 0);
          break;
        case 'arrowup':
          this.s.nudge(0, -step);
          break;
        case 'arrowdown':
          this.s.nudge(0, step);
          break;
        default:
          return;
      }
    } else return;
    event.preventDefault();
    event.stopPropagation();
  }
}
