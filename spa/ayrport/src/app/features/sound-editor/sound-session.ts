import { Injectable, computed, signal, type OnDestroy } from '@angular/core';
import { type LoadSource, readOriginal, readProject } from './sound-files';
import {
  type SoundProject,
  type SoundSelection,
  type SoundNote,
  type Instrument,
  type EventNote,
  type Track,
  type Section,
  type Bar,
  type Clip,
  bars,
  blank,
  check,
  emptyBar,
  maxBytes,
  maxFrames,
  mix,
  proposed,
  select,
  splitClip,
  stepFrame,
  validateProject,
} from './sound-project';
import { Audition } from './sound-render';

type Arrange = 'append' | 'copy' | 'left' | 'right' | 'delete' | 'extend' | 'shorten';
interface State {
  doc: SoundProject;
  first: number;
  last: number;
}
const initial = (doc: SoundProject): State => ({ doc, first: 1, last: 1 });

@Injectable()
export class SoundSession implements OnDestroy {
  private readonly state = signal(initial(blank()));
  private readonly past = signal<State[]>([]);
  private readonly future = signal<State[]>([]);
  private readonly player = new Audition();
  private revision = 0;
  readonly instrument = signal<Instrument>('keys');
  readonly doc = computed(() => this.state().doc);
  readonly timeline = computed(() => bars(this.doc()));
  readonly first = computed(() => this.state().first);
  readonly last = computed(() => this.state().last);
  readonly bar = computed(() => this.timeline()[this.first() - 1]);
  readonly track = computed(() =>
    this.doc().tracks.find((t) => t.instrument === this.instrument())!
  );
  readonly selection = computed(() =>
    select(this.doc(), this.instrument(), this.first(), this.last())
  );
  readonly section = computed(() => this.doc().sections.find((s) => s.bars.includes(this.bar()))!);
  readonly canUndo = computed(() => this.past().length > 0);
  readonly canRedo = computed(() => this.future().length > 0);
  readonly position = signal<number | null>(null);
  readonly error = signal('');
  onChange = () => {};

  ngOnDestroy() {
    this.revision++;
    this.stop();
  }

  stop() {
    this.player.stop();
    this.position.set(null);
  }

  async play(loop: boolean) {
    this.error.set('');
    const doc = this.doc();
    const range: [number, number] = [
      stepFrame((this.first() - 1) * 16, doc.bpm),
      stepFrame(this.last() * 16, doc.bpm),
    ];
    try {
      await this.player.play(doc, loop ? range : undefined, (frame) => this.position.set(frame));
    } catch (e) {
      this.stop();
      this.fail(e);
    }
  }

  fail(e: unknown) {
    this.error.set(e instanceof Error ? e.message : 'Could not update your track.');
  }
  guard(action: () => void) {
    this.error.set('');
    try {
      action();
    } catch (e) {
      this.fail(e);
    }
  }

  private restore(state: State) {
    this.stop();
    this.revision++;
    this.error.set('');
    this.state.set(state);
    this.onChange();
  }

  private replace(doc: SoundProject) {
    this.past.set([]);
    this.future.set([]);
    this.instrument.set('keys');
    this.restore(initial(doc));
  }

  reset() {
    this.replace(blank());
  }
  private checkRevision(version: number) {
    check(this.revision === version, 'The project changed. Open the file again.');
  }
  async open(file: File, load?: LoadSource) {
    const version = this.revision;
    const doc = await readProject(file, load);
    this.checkRevision(version);
    this.replace(doc);
  }

  private commit(doc: SoundProject, first = this.first(), last = this.last()) {
    validateProject(doc);
    // Never clone PCM on an edit. Drop the oldest undo entries when retaining a
    // removed source would exceed the budget for decoded or original audio.
    const history = [...this.past(), this.state()].slice(-50);
    const kept = new Set(doc.originals);
    for (let i = history.length - 1; i >= 0; i--) {
      history[i].doc.originals.forEach((o) => kept.add(o));
      if (
        [...kept].reduce((n, o) => n + o.audio.length, 0) > maxFrames * 1.25 ||
        [...kept].reduce((n, o) => n + o.bytes.length, 0) > maxBytes * 1.25
      ) {
        history.splice(0, i + 1);
        break;
      }
    }
    this.past.set(history);
    this.future.set([]);
    this.restore({ doc, first, last });
  }

  undo(redo = false) {
    const [from, to] = redo ? [this.future, this.past] : [this.past, this.future];
    const next = from().at(-1);
    if (!next) return;
    from.update((items) => items.slice(0, -1));
    to.update((items) => [...items, this.state()]);
    this.restore(next);
  }

  set(patch: Partial<SoundProject>) {
    this.guard(() => this.commit({ ...this.doc(), ...patch }));
  }
  choose(first: number, last = first) {
    this.guard(() => {
      check(
        Number.isInteger(first) &&
          Number.isInteger(last) &&
          first >= 1 &&
          last >= first &&
          last - first < 8 &&
          last <= this.timeline().length,
        'Choose up to eight consecutive bars.'
      );
      this.stop();
      this.state.update((s) => ({ ...s, first, last }));
    });
  }

  private changeSection(patch: Partial<Section>) {
    this.set({
      sections: this.doc().sections.map((s) => (s === this.section() ? { ...s, ...patch } : s)),
    });
  }
  rename(name: string) {
    this.changeSection({ name });
  }
  private changeBar(patch: Partial<Bar>) {
    this.changeSection({
      bars: this.section().bars.map((b) => (b === this.bar() ? { ...b, ...patch } : b)),
    });
  }
  lock() {
    this.changeBar({ locked: !this.bar().locked });
  }
  toggle(note: EventNote) {
    if (this.bar().locked) return;
    const notes = this.bar().notes;
    const existing = notes.find(
      (n) =>
        n.instrument === note.instrument &&
        n.pitch === note.pitch &&
        note.step >= n.step &&
        note.step < n.step + n.length
    );
    this.changeBar({ notes: existing ? notes.filter((n) => n !== existing) : [...notes, note] });
  }
  clear() {
    if (!this.bar().locked)
      this.changeBar({ notes: this.bar().notes.filter((n) => n.instrument !== this.instrument()) });
  }
  accept(selection: SoundSelection, notes: SoundNote[], credit: string) {
    check(
      JSON.stringify(selection) === JSON.stringify(this.selection()),
      'The selection changed. Review another suggestion.'
    );
    this.commit(proposed(this.doc(), this.selection(), notes, credit));
  }

  arrange(action: Arrange) {
    this.guard(() => {
      const sections = [...this.doc().sections];
      const section = this.section();
      const index = sections.indexOf(section);
      let target = index;
      switch (action) {
        case 'append':
          target = sections.length;
          sections.push({
            name: 'Section ' + (target + 1),
            bars: Array.from({ length: 4 }, emptyBar),
          });
          break;
        case 'copy':
          target = index + 1;
          sections.splice(target, 0, structuredClone(section));
          break;
        case 'extend':
          sections[index] = { ...section, bars: [...section.bars, emptyBar()] };
          break;
        case 'shorten':
          check(section.bars.length > 1, 'Keep at least one bar in each section.');
          sections[index] = { ...section, bars: section.bars.slice(0, -1) };
          break;
        case 'delete':
          check(sections.length > 1, 'Keep at least one section.');
          sections.splice(index, 1);
          target = Math.min(index, sections.length - 1);
          break;
        case 'left':
        case 'right':
          target += action === 'left' ? -1 : 1;
          check(sections[target], 'This section cannot move any further.');
          [sections[index], sections[target]] = [sections[target], section];
          break;
      }
      const doc = { ...this.doc(), sections };
      const timeline = bars(doc);
      check(
        this.timeline().every((b, i) => !b.locked || b === timeline[i]),
        'Unlock affected bars before moving or removing them.'
      );
      const first = timeline.indexOf(sections[target].bars[0]) + 1;
      this.commit(doc, first, first);
    });
  }

  setTrack(track: Track) {
    this.set({
      tracks: this.doc().tracks.map((t) => (t.instrument === track.instrument ? track : t)),
    });
  }

  async addClip(file: File, credit: string, provenance: string) {
    const version = this.revision;
    const doc = this.doc();
    check(
      file.size + doc.originals.reduce((sum, o) => sum + o.bytes.length, 0) <= maxBytes,
      'Use up to 96 MiB of original audio.'
    );
    const source = await readOriginal(file, credit, provenance);
    this.checkRevision(version);
    const clip: Clip = {
      id: crypto.randomUUID(),
      source: source.id,
      start: 0,
      from: 0,
      to: source.audio.length,
      fadeIn: 0,
      fadeOut: 0,
      ...mix(),
    };
    this.commit({ ...doc, originals: [...doc.originals, source], clips: [...doc.clips, clip] });
    return source.id;
  }
  original(id: string) {
    const source = this.doc().originals.find((o) => o.id === id);
    check(source, 'This recording is no longer in the project.');
    return source;
  }
  setClip(clip: Clip) {
    this.set({ clips: this.doc().clips.map((c) => (c.id === clip.id ? clip : c)) });
  }
  remove(clip: Clip) {
    const clips = this.doc().clips.filter((c) => c !== clip);
    this.set({
      clips,
      originals: this.doc().originals.filter((o) => clips.some((c) => c.source === o.id)),
    });
  }
  split(clip: Clip, at: number) {
    this.guard(() =>
      this.commit({
        ...this.doc(),
        clips: this.doc().clips.flatMap((c) => (c === clip ? splitClip(c, at) : [c])),
      })
    );
  }
}
