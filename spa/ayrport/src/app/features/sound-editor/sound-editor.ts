import { Component, computed, inject, input, output, signal, type OnDestroy } from '@angular/core';
import { mp3 } from '../studio-media/mp3';
import { SoundClip } from './sound-clip';
import { SoundNumber } from './sound-controls';
import { type LoadSource, fitsProject, projectFile, sizeIssue } from './sound-files';
import {
  type SoundNote,
  type SoundSelection,
  check,
  duration,
  maxBytes,
  seconds,
} from './sound-project';
import { renderWav } from './sound-render';
import { SoundRoll } from './sound-roll';
import { SoundSession } from './sound-session';

export type { SoundNote, SoundSelection } from './sound-project';
export interface SoundExport {
  file: File;
  credit: string;
}

function download(file: File) {
  const anchor = document.createElement('a');
  anchor.download = file.name;
  anchor.href = URL.createObjectURL(file);
  anchor.click();
  setTimeout(() => URL.revokeObjectURL(anchor.href), 30000);
}

@Component({
  selector: 'app-sound-editor',
  providers: [SoundSession],
  imports: [SoundRoll, SoundNumber, SoundClip],
  templateUrl: './sound-editor.html',
  styleUrls: ['./sound-controls.css', './sound-editor.css'],
  host: { '(keydown)': 'shortcut($event)' },
})
export class SoundEditor implements OnDestroy {
  readonly s = inject(SoundSession);
  readonly dirty = input(false);
  readonly changed = output<void>();
  readonly replaced = output<void>();
  readonly review = output<SoundExport>();
  readonly selection = this.s.selection;
  readonly sourceName = computed(() => this.s.doc().name);
  readonly clipIds = computed(() => this.s.doc().originals.map((o) => o.id));
  readonly busy = signal(false);
  readonly pendingProject = signal<File | null>(null);
  readonly sizeWarning = computed(() => (fitsProject(this.s.doc()) ? '' : sizeIssue));
  readonly length = computed(() => duration(this.s.doc()));
  readonly lastPossible = computed(() => Math.min(this.s.first() + 7, this.s.timeline().length));
  readonly large = computed(() => this.length() * 4 + 44 > maxBytes);
  readonly seconds = seconds;
  readonly sections = computed(() => {
    let start = 1;
    return this.s.doc().sections.map((s) => {
      const first = start;
      start += s.bars.length;
      return { name: s.name, first, bars: s.bars };
    });
  });
  readonly accepted = computed(() => [
    ...new Set(this.s.timeline().flatMap((b) => b.notes.map((n) => n.credit).filter(Boolean))),
  ]);
  private destroyed = false;
  constructor() {
    this.s.onChange = () => {
      // An edit, undo or Library switch invalidates any outstanding replacement prompt.
      this.pendingProject.set(null);
      this.changed.emit();
    };
  }
  ngOnDestroy() {
    this.destroyed = true;
  }

  reset() {
    this.s.reset();
  }
  stop() {
    this.s.stop();
  }
  importProject(file: File, load?: LoadSource) {
    return this.s.open(file, load);
  }
  projectFile(references?: Map<string, string>) {
    return projectFile(this.s.doc(), references);
  }
  clipBytes(id: string) {
    return this.s.original(id).bytes.slice();
  }
  addClip(file: File, credit = '', provenance = '') {
    return this.s.addClip(file, credit, provenance);
  }
  acceptNotes(selection: SoundSelection, notes: SoundNote[], credit: string) {
    this.s.accept(selection, notes, credit);
  }

  save() {
    this.s.guard(() => download(this.projectFile()));
  }
  private async attempt(action: () => Promise<void>) {
    if (this.busy()) return;
    this.s.stop();
    this.busy.set(true);
    this.s.error.set('');
    try {
      await action();
    } catch (e) {
      this.s.fail(e);
    } finally {
      this.busy.set(false);
    }
  }

  choose(input: HTMLInputElement, project: boolean) {
    const file = input.files?.[0];
    input.value = '';
    if (!file || this.busy()) return;
    this.pendingProject.set(null);
    if (!project)
      return this.attempt(async () => {
        await this.addClip(file);
      });
    if (this.dirty()) {
      this.pendingProject.set(file);
      return;
    }
    return this.openLocal(file);
  }

  confirmReplacement() {
    const file = this.pendingProject();
    if (!file) return;
    this.pendingProject.set(null);
    return this.openLocal(file);
  }

  private openLocal(file: File) {
    return this.attempt(async () => {
      await this.importProject(file);
      this.replaced.emit();
    });
  }

  prepare(review: boolean, compressed = false, stem?: string) {
    return this.attempt(async () => {
      const doc = this.s.doc();
      const current = () => this.s.doc() === doc && !this.destroyed;
      const result = await renderWav(doc, stem, current);
      const file = compressed ? await mp3(result.file) : result.file;
      check(current(), 'The project changed. Render again.');
      if (review) {
        check(file.size <= maxBytes, 'Choose MP3 to keep the mix within 96 MiB.');
        this.review.emit({ file, credit: result.credit });
      } else download(file);
    });
  }

  shortcut(event: KeyboardEvent) {
    if (
      event.target instanceof HTMLInputElement ||
      event.target instanceof HTMLSelectElement ||
      event.isComposing
    )
      return;
    if (event.key === 'Escape' && this.s.position() !== null) this.s.stop();
    else if ((event.ctrlKey || event.metaKey) && ['z', 'y'].includes(event.key.toLowerCase()))
      this.s.undo(event.shiftKey || event.key.toLowerCase() === 'y');
    else return;
    event.preventDefault();
    event.stopPropagation();
  }
}
