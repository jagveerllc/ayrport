import { filename, pcm, wavHeader } from './sound-files';
import {
  type SoundProject,
  type EventNote,
  type Mix,
  type Clip,
  RATE,
  bars,
  check,
  duration,
  stepFrame,
} from './sound-project';

const turn = 2 * Math.PI;
const blockSize = RATE * 2;

/** Bank v1. Each sample is a pure function of its offset in the note. This makes a
 * loop and any chunk of an offline render agree, even partway through a drum hit. */
function voice(note: EventNote) {
  const omega = turn * 440 * 2 ** ((note.pitch - 69) / 12);
  switch (note.instrument) {
    case 'bass':
      return (t: number) =>
        0.34 * Math.exp(-1.1 * t) * (Math.sin(t * omega) + 0.23 * Math.sin(2 * t * omega));
    case 'bell':
      return (t: number) =>
        0.25 *
        Math.exp(-3 * t) *
        (Math.sin(t * omega) +
          0.45 * Math.sin(2.01 * t * omega) +
          0.16 * Math.sin(4.17 * t * omega));
    case 'keys':
      return (t: number) =>
        0.24 *
        Math.exp(-1.8 * t) *
        (Math.sin(t * omega) + 0.31 * Math.sin(2 * t * omega) + 0.09 * Math.sin(3 * t * omega));
    case 'kit':
      switch (note.pitch) {
        case 36:
          return (t: number) =>
            0.64 * Math.exp(-12 * t) * Math.sin(turn * (48 * t + 2.2 * (1 - Math.exp(-58 * t))));
        case 45:
          return (t: number) =>
            0.47 * Math.exp(-10 * t) * Math.sin(turn * (110 * t + 1.3 * (1 - Math.exp(-42 * t))));
        case 38:
          return (t: number, i: number) =>
            0.4 * Math.exp(-19 * t) * (0.62 * noise(i) + 0.38 * Math.sin(turn * 182 * t));
        default:
          return (t: number, i: number) => 0.18 * Math.exp(-48 * t) * (noise(i) - noise(i + 1));
      }
  }
}

function noise(i: number) {
  const n = Math.imul(i ^ 0x531f42ab, 0x45d9f3b);
  return Math.imul(n ^ (n >>> 16), 0x27d4eb2d) / 2147483648;
}

type Stereo = [Float32Array<ArrayBuffer>, Float32Array<ArrayBuffer>];
interface Source {
  start: number;
  end: number;
  mix: Mix;
  credit: string;
  sample?: (t: number, i: number) => number;
  velocity?: number;
  recording?: { clip: Clip; audio: AudioBuffer };
}

/** Stems retain the same origin and end as the master, so they align when imported. */
export function plan(doc: SoundProject, stem?: string) {
  const sources: Source[] = [];
  const length = duration(doc);
  const solo = [...doc.tracks, ...doc.clips].some((m) => m.solo);
  const include = (m: Mix, id: string) =>
    m.gain > 0 && (stem ? stem === id : !m.mute && (!solo || m.solo));
  bars(doc).forEach(({ notes }, index) => {
    for (const note of notes) {
      const track = doc.tracks.find((t) => t.instrument === note.instrument)!;
      if (!include(track, note.instrument)) continue;
      const step = index * 16 + note.step;
      sources.push({
        start: stepFrame(step, doc.bpm),
        end: stepFrame(step + note.length, doc.bpm),
        mix: track,
        sample: voice(note),
        velocity: note.velocity / 127,
        credit: note.credit,
      });
    }
  });
  for (const clip of doc.clips) {
    if (!include(clip, clip.id)) continue;
    const original = doc.originals.find((o) => o.id === clip.source)!;
    sources.push({
      start: clip.start,
      end: clip.start + clip.to - clip.from,
      mix: clip,
      recording: { clip, audio: original.audio },
      credit: original.credit,
    });
  }
  const credit = [
    ...new Set([doc.credit, ...sources.map((s) => s.credit)].map((s) => s.trim()).filter(Boolean)),
  ].join(' · ');
  return { sources, length, credit };
}
type Plan = ReturnType<typeof plan>;

export function renderBlock(plan: Plan, start: number, length: number): Stereo {
  const left = new Float32Array(length),
    right = new Float32Array(length);
  for (const source of plan.sources) {
    const begin = Math.max(source.start, start),
      end = Math.min(source.end, start + length);
    if (end <= begin) continue;
    const { gain, pan } = source.mix;
    const l = (gain / 100) * Math.min(1, 1 - pan / 100),
      r = (gain / 100) * Math.min(1, 1 + pan / 100);
    if (source.recording) {
      const { audio, clip } = source.recording;
      const a = audio.getChannelData(0),
        b = audio.getChannelData(audio.numberOfChannels - 1);
      for (let frame = begin; frame < end; frame++) {
        const offset = frame - source.start;
        const envelope = Math.min(
          1,
          clip.fadeIn ? offset / clip.fadeIn : 1,
          clip.fadeOut ? (source.end - frame - 1) / clip.fadeOut : 1
        );
        left[frame - start] += l * envelope * a[clip.from + offset];
        right[frame - start] += r * envelope * b[clip.from + offset];
      }
    } else {
      const sample = source.sample!;
      for (let frame = begin; frame < end; frame++) {
        const i = frame - source.start;
        const envelope = Math.min(1, i / 110, (source.end - frame - 1) / 440);
        const v = source.velocity! * envelope * sample(i / RATE, i);
        left[frame - start] += l * v;
        right[frame - start] += r * v;
      }
    }
  }
  return [left, right];
}

function playable(plan: Plan, start: number, end: number) {
  check(
    plan.sources.some((s) => s.end > start && s.start < end),
    'Add a note or recording and check mute, gain and solo.'
  );
}

export async function renderWav(doc: SoundProject, stem?: string, current = () => true) {
  const mix = plan(doc, stem);
  playable(mix, 0, mix.length);
  check(mix.length >= RATE / 10, 'A track must last at least 0.1 seconds.');
  const parts: BlobPart[] = [wavHeader(mix.length, 2, RATE)];
  // Bound scratch space and yield periodically even on the longest allowed master.
  for (let start = 0; start < mix.length; start += blockSize) {
    if (start % (8 * blockSize) === 0) await new Promise((resolve) => setTimeout(resolve, 0));
    check(current(), 'The project changed. Render again.');
    parts.push(pcm(renderBlock(mix, start, Math.min(blockSize, mix.length - start))));
  }
  const file = new File(parts, filename(doc) + (stem ? '-' + stem : '') + '.wav', {
    type: 'audio/wav',
  });
  return { file, credit: mix.credit };
}

export class Audition {
  private context?: AudioContext;
  private timer?: ReturnType<typeof setInterval>;

  stop() {
    clearInterval(this.timer);
    void this.context?.close();
    this.context = undefined;
  }

  async play(
    doc: SoundProject,
    range: [number, number] | undefined,
    position: (frame: number | null) => void
  ) {
    this.stop();
    const mix = plan(doc);
    const [start, end] = range ?? [0, mix.length];
    playable(mix, start, end);
    const context = new AudioContext();
    this.context = context;
    await context.resume();
    if (this.context !== context) return;
    // Keep only a short playback queue in memory, independent of total project length.
    let cursor = start,
      next = 0;
    const schedule = () => {
      const count = Math.min(blockSize, end - cursor);
      const data = renderBlock(mix, cursor, count);
      const source = context.createBufferSource();
      source.buffer = context.createBuffer(2, count, RATE);
      data.forEach((channel, i) => source.buffer!.copyToChannel(channel, i));
      source.connect(context.destination);
      next = Math.max(next, context.currentTime);
      source.start(next);
      next += count / RATE;
      cursor += count;
      if (range && cursor >= end) cursor = start;
    };
    schedule();
    const origin = next - Math.min(blockSize, end - start) / RATE;
    position(start);
    this.timer = setInterval(() => {
      const elapsed = Math.round((context.currentTime - origin) * RATE);
      if (!range && elapsed >= end) {
        this.stop();
        position(null);
        return;
      }
      position(start + (elapsed % (end - start)));
      if (cursor < end && next - context.currentTime < 1.2) schedule();
    }, 60);
  }
}
