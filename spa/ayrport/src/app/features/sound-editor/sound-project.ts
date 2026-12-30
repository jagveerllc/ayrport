/** A bar is always 4/4. Steps and lengths are sixteenths, pitches and velocities use MIDI units. */
export interface SoundNote {
  bar: number;
  step: number;
  pitch: number;
  length: number;
  velocity: number;
}

export interface SoundSelection {
  instrument: string;
  bpm: number;
  firstBar: number;
  lastBar: number;
  lockedBars: number[];
  notes: SoundNote[];
}

export const instruments = {
  keys: 'Soft keys',
  bass: 'Round bass',
  bell: 'Glass bell',
  kit: 'Beat kit',
};
export type Instrument = keyof typeof instruments;
export const voices = Object.keys(instruments) as Instrument[];
export const kit = new Map([
  [36, 'Kick'],
  [38, 'Snare'],
  [42, 'Hat'],
  [45, 'Tom'],
]);
export const bank = 'ayrport-synth/1';
export const RATE = 44100;
export const maxFrames = RATE * 900;
export const maxBytes = 96 * 1024 * 1024;
export const frames = (seconds: number) => Math.round(seconds * RATE);
export const seconds = (frames: number) => frames / RATE;
export const stepFrame = (step: number, bpm: number) => frames((step * 15) / bpm);

export interface Mix {
  gain: number;
  pan: number;
  mute: boolean;
  solo: boolean;
}
export interface Track extends Mix {
  instrument: Instrument;
}
export interface EventNote extends Omit<SoundNote, 'bar'> {
  instrument: Instrument;
  credit: string;
}
export interface Bar {
  locked: boolean;
  notes: EventNote[];
}
export interface Section {
  name: string;
  bars: Bar[];
}
export interface Original {
  id: string;
  name: string;
  credit: string;
  provenance: string;
  sha256: string;
  bytes: Uint8Array<ArrayBuffer>;
  audio: AudioBuffer;
}

/** All clip offsets are integer PCM frames. End is exclusive, so a split never repeats a sample. */
export interface Clip extends Mix {
  id: string;
  source: string;
  start: number;
  from: number;
  to: number;
  fadeIn: number;
  fadeOut: number;
}
export interface Score {
  version: 1;
  bank: string;
  name: string;
  credit: string;
  bpm: number;
  tracks: Track[];
  sections: Section[];
  clips: Clip[];
}
export interface SoundProject extends Score {
  originals: Original[];
}

export const mix = (): Mix => ({ gain: 100, pan: 0, mute: false, solo: false });
export const emptyBar = (): Bar => ({ locked: false, notes: [] });
export function blank(): SoundProject {
  return {
    version: 1,
    bank,
    name: 'Untitled track',
    credit: '',
    bpm: 120,
    tracks: voices.map((instrument) => ({ instrument, ...mix() })),
    sections: [{ name: 'A', bars: Array.from({ length: 4 }, emptyBar) }],
    originals: [],
    clips: [],
  };
}

export const bars = (doc: Score) => doc.sections.flatMap((s) => s.bars);
export function duration(doc: Score) {
  const timeline = bars(doc);
  const scoreFrames = timeline.some((b) => b.notes.length)
    ? stepFrame(timeline.length * 16, doc.bpm)
    : 0;
  return Math.max(scoreFrames, ...doc.clips.map((c) => c.start + c.to - c.from));
}

export function select(
  doc: Score,
  instrument: Instrument,
  firstBar: number,
  lastBar: number
): SoundSelection {
  const lockedBars: number[] = [];
  const notes: SoundNote[] = [];
  bars(doc)
    .slice(firstBar - 1, lastBar)
    .forEach((b, index) => {
      const bar = firstBar + index;
      if (b.locked) {
        lockedBars.push(bar);
        return;
      }
      for (const n of b.notes) {
        if (n.instrument === instrument) {
          const { step, length, pitch, velocity } = n;
          notes.push({ bar, step, length, pitch, velocity });
        }
      }
    });
  return { instrument, bpm: doc.bpm, firstBar, lastBar, lockedBars, notes };
}

export function check(
  ok: unknown,
  message = 'Invalid sound project or unsupported instrument bank.'
): asserts ok {
  if (!ok) throw new Error(message);
}

export function fields(obj: unknown, required: string) {
  const keys = required.split(' ');
  check(
    obj &&
      typeof obj === 'object' &&
      Object.keys(obj).length === keys.length &&
      keys.every((k) => Object.hasOwn(obj, k))
  );
}

const integer = (n: number, low: number, high: number) =>
  Number.isInteger(n) && n >= low && n <= high;
export const label = (s: string, length: number) => typeof s === 'string' && s.length <= length;
export const validId = (s: string) => typeof s === 'string' && /^[a-zA-Z0-9_-]{1,64}$/.test(s);

function validateMix(m: Mix) {
  check(
    integer(m.gain, 0, 200) &&
      integer(m.pan, -100, 100) &&
      typeof m.mute === 'boolean' &&
      typeof m.solo === 'boolean',
    'Use whole numbers for gain (0–200%) and pan (−100 to 100).'
  );
}

function validateBar(bar: Bar) {
  fields(bar, 'locked notes');
  check(typeof bar.locked === 'boolean' && Array.isArray(bar.notes) && bar.notes.length <= 256);
  const occupied = new Map<string, number>();
  for (const n of bar.notes) {
    fields(n, 'instrument step pitch velocity length credit');
    check(voices.includes(n.instrument) && label(n.credit, 500));
    check(
      integer(n.step, 0, 15) &&
        integer(n.length, 1, 16 - n.step) &&
        integer(n.velocity, 1, 127) &&
        (n.instrument === 'kit' ? kit.has(n.pitch) : integer(n.pitch, 36, 83)),
      'Keep each note in one bar, with velocity 1–127 and a supported pitch.'
    );
    const key = n.instrument + n.pitch;
    const steps = ((1 << n.length) - 1) << n.step;
    const used = occupied.get(key) ?? 0;
    check(
      !(used & steps),
      'Notes on the same key overlap. Reduce the length or choose an empty step.'
    );
    occupied.set(key, used | steps);
  }
}

/** Validate the complete score before decoding any source or committing an edit. */
export function validate(doc: Score, originals: { id: string; length: number }[]) {
  fields(doc, 'version bank name credit bpm tracks sections clips');
  check(doc.version === 1 && doc.bank === bank && label(doc.name, 100) && label(doc.credit, 500));
  check(integer(doc.bpm, 40, 240), 'Set the tempo to a whole number from 40 to 240 BPM.');
  check(Array.isArray(doc.tracks) && doc.tracks.length === voices.length);
  doc.tracks.forEach((track, i) => {
    fields(track, 'instrument gain pan mute solo');
    check(track.instrument === voices[i]);
    validateMix(track);
  });
  check(Array.isArray(doc.sections) && integer(doc.sections.length, 1, 64), 'Use 1–64 sections.');
  let count = 0;
  let events = 0;
  for (const part of doc.sections) {
    fields(part, 'name bars');
    check(label(part.name, 50) && Array.isArray(part.bars) && part.bars.length > 0);
    count += part.bars.length;
    check(
      count <= 900 && stepFrame(count * 16, doc.bpm) <= maxFrames,
      'Keep the arrangement within 900 seconds.'
    );
    for (const bar of part.bars) {
      validateBar(bar);
      events += bar.notes.length;
      check(events <= 16384, 'Use at most 16,384 notes.');
    }
  }
  check(Array.isArray(doc.clips) && doc.clips.length <= 64, 'Use up to 64 clips.');
  const ids = new Set<string>();
  for (const c of doc.clips) {
    fields(c, 'id source start from to fadeIn fadeOut gain pan mute solo');
    check(validId(c.id) && !ids.has(c.id) && !voices.some((id) => id === c.id));
    ids.add(c.id);
    validateMix(c);
    const source = originals.find((o) => o.id === c.source);
    check(
      source && integer(c.from, 0, source.length - 1) && integer(c.to, c.from + 1, source.length),
      'Set trim out after trim in, within the recording.'
    );
    const length = c.to - c.from;
    check(integer(c.start, 0, maxFrames - length), 'Keep every clip within 900 seconds.');
    check(
      integer(c.fadeIn, 0, length) && integer(c.fadeOut, 0, length - c.fadeIn),
      'The fades must fit in the trimmed clip.'
    );
  }
  check(originals.length === new Set(doc.clips.map((c) => c.source)).size);
}

export function validateProject({ originals, ...score }: SoundProject) {
  validate(
    score,
    originals.map((o) => ({ id: o.id, length: o.audio.length }))
  );
  check(
    originals.reduce((sum, o) => sum + o.audio.length, 0) <= maxFrames,
    'Keep original recordings within 900 seconds in total.'
  );
  check(
    originals.reduce((sum, o) => sum + o.bytes.length, 0) <= maxBytes,
    'Use up to 96 MiB of original audio.'
  );
}

/** Proposals are additions only. A bad event rejects the entire batch. */
export function proposed(
  doc: SoundProject,
  selection: SoundSelection,
  notes: SoundNote[],
  credit: string
): SoundProject {
  const instrument = selection.instrument as Instrument;
  check(
    voices.includes(instrument) &&
      integer(selection.firstBar, 1, selection.lastBar) &&
      integer(selection.lastBar, 1, bars(doc).length) &&
      selection.lastBar - selection.firstBar < 8
  );
  check(Array.isArray(notes) && integer(notes.length, 1, 24) && label(credit, 500));
  const sections = structuredClone(doc.sections);
  const timeline = bars({ ...doc, sections });
  for (const n of notes) {
    fields(n, 'bar step pitch length velocity');
    check(
      integer(n.bar, selection.firstBar, selection.lastBar) && !timeline[n.bar - 1].locked,
      'Choose only unlocked bars in this selection.'
    );
    const { bar, ...event } = n;
    timeline[bar - 1].notes.push({ ...event, instrument, credit });
  }
  const result = { ...doc, sections };
  validateProject(result);
  return result;
}

export function splitClip(clip: Clip, at: number): Clip[] {
  check(integer(at, clip.from + 1, clip.to - 1), 'Split between trim in and trim out.');
  check(at >= clip.from + clip.fadeIn && at <= clip.to - clip.fadeOut, 'Split outside the fades.');
  return [
    { ...clip, to: at, fadeOut: 0 },
    { ...clip, id: crypto.randomUUID(), start: clip.start + at - clip.from, from: at, fadeIn: 0 },
  ];
}
