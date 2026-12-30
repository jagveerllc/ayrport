import { afterEach, describe, expect, it, vi } from 'vitest';
import { File as NodeFile } from 'node:buffer';
import { maxProjectBytes, projectFile, readProject, wav } from './sound-files';
import {
  type EventNote,
  type SoundNote,
  RATE,
  blank,
  duration,
  maxFrames,
  stepFrame,
  validateProject,
} from './sound-project';
import { plan, renderBlock, renderWav } from './sound-render';
import { SoundSession } from './sound-session';

const event: EventNote = {
  instrument: 'keys',
  pitch: 65,
  step: 3,
  length: 2,
  velocity: 97,
  credit: '',
};
const note: SoundNote = { bar: 2, pitch: 72, step: 3, length: 2, velocity: 81 };
function recording(length = RATE) {
  const data = new Float32Array(length).fill(0.5);
  return {
    length,
    numberOfChannels: 1,
    sampleRate: RATE,
    getChannelData: () => data,
  } as unknown as AudioBuffer;
}

function stubAudio() {
  // jsdom's File lacks the browser arrayBuffer/text methods.
  vi.stubGlobal('File', NodeFile);
  const decoded = recording();
  const decode = vi.fn().mockResolvedValue(decoded);
  vi.stubGlobal(
    'OfflineAudioContext',
    class {
      decodeAudioData = decode;
    }
  );
  return { decode, file: wav(decoded, 'take.wav') };
}

describe('Sound editor', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('preserves bank, timing, noise and mix when reopening and editing a different bar', async () => {
    stubAudio();
    const s = new SoundSession();
    s.set({ bpm: 137 });
    s.toggle(event);
    s.toggle({ ...event, instrument: 'kit', pitch: 38 });
    const original = plan(s.doc());
    expect(original.length).toBe(stepFrame(64, 137));
    const first = renderBlock(original, 0, stepFrame(16, 137))[0];
    expect(first.slice(0, stepFrame(3, 137)).some((v) => v !== 0)).toBe(false);
    expect(first.some((v) => v !== 0)).toBe(true);
    const file = projectFile(s.doc());
    s.reset();
    await s.open(file);
    expect(s.canUndo()).toBe(false);
    s.choose(3);
    s.toggle({ ...event, instrument: 'bell' });
    expect(renderBlock(plan(s.doc()), 0, first.length)[0].every((v, i) => v === first[i])).toBe(
      true
    );
    expect(renderBlock(plan(s.doc()), first.length - 11, 11)[0]).toEqual(first.slice(-11));
    const stem = await renderWav(s.doc(), 'kit');
    expect(stem.file.type).toBe('audio/wav');
    expect(stem.file.size).toBe(44 + 4 * original.length);
    const header = new DataView(await stem.file.slice(0, 44).arrayBuffer());
    expect(header.getUint32(24, true)).toBe(RATE);
    expect(header.getUint16(22, true)).toBe(2);
    expect(header.getUint16(34, true)).toBe(16);
  });

  it('round trips the exact original once, split positions, credits and private provenance', async () => {
    const { file } = stubAudio();
    const s = new SoundSession();
    const id = await s.addClip(file, 'Singer', 'Private evidence 123');
    s.setClip({
      ...s.doc().clips[0],
      start: 2000,
      from: 100,
      to: 40000,
      fadeIn: 150,
      fadeOut: 200,
      pan: -100,
      gain: 50,
    });
    const doc = s.doc();
    const [left, right] = renderBlock(plan(doc), 0, RATE);
    expect(left[2000]).toBe(0);
    expect(left[2075]).toBe(0.125);
    expect(left[2160]).toBe(0.25);
    expect(left[41899]).toBe(0);
    expect(right.every((v) => v === 0)).toBe(true);
    s.split(doc.clips[0], 25000);
    expect(s.doc().clips[1]).toMatchObject({ start: 26900, from: 25000, source: id, fadeIn: 0 });
    expect(s.doc().originals).toHaveLength(1);
    const saved = projectFile(s.doc());
    s.undo();
    expect(s.doc()).toBe(doc);
    s.undo(true);
    s.remove(s.doc().clips[0]);
    expect(s.original(id)).toBe(doc.originals[0]);
    s.remove(s.doc().clips[0]);
    expect(() => s.original(id)).toThrow(/no longer/);
    await s.open(saved);
    expect(s.original(id).provenance).toBe('Private evidence 123');
    expect(s.original(id).bytes.every((b, i) => b === doc.originals[0].bytes[i])).toBe(true);
    const reopened = plan(s.doc());
    expect(reopened.credit).toBe('Singer');
    expect(renderBlock(reopened, 0, RATE)[0].every((v, i) => v === left[i])).toBe(true);
  });

  it('pins only chosen originals, verifies them on reload and keeps Library identifiers out of disk exports', async () => {
    const { file, decode } = stubAudio();
    const session = new SoundSession();
    const id = await session.addClip(file, 'Singer', 'Evidence');
    await session.addClip(file, 'Other', '');
    const versionId = crypto.randomUUID();
    const linked = projectFile(session.doc(), new Map([[id, versionId]]));
    const data = JSON.parse(await linked.text());
    expect(data.sources[0].versionId).toBe(versionId);
    expect(data.sources[0].bytes).toBeUndefined();
    expect(data.sources[1].bytes).toBeTruthy();
    const previous = session.doc();
    await expect(session.open(linked)).rejects.toThrow(/from Library/);
    const wrong = new File([new Uint8Array(file.size)], 'changed.wav');
    await expect(session.open(linked, async () => wrong)).rejects.toThrow(/verified/);
    expect(session.doc()).toBe(previous);
    expect(decode).toHaveBeenCalledTimes(2);
    const load = vi.fn(async () => file);
    await session.open(linked, load);
    expect(load).toHaveBeenCalledExactlyOnceWith(versionId, id);
    expect(session.canUndo()).toBe(false);
    const disk = projectFile(session.doc());
    expect(await disk.text()).not.toContain(versionId);
    await session.open(disk);
    expect(session.original(id).sha256).toBe(data.sources[0].sha256);
    expect(session.original(id).provenance).toBe('Evidence');
    expect(session.original(id).credit).toBe('Singer');
    const bad = new File(
      [JSON.stringify({ ...data, sources: [data.sources[0], { ...data.sources[1], versionId }] })],
      'bad.json'
    );
    await expect(session.open(bad, load)).rejects.toThrow();
    expect(load).toHaveBeenCalledTimes(1);
  });

  it('retains a 25 MiB original on disk and limits Library saves to 32 MiB', async () => {
    stubAudio();
    const bytes = new Uint8Array(25 * 1024 * 1024);
    bytes[bytes.length - 1] = 71;
    const file = new File([bytes], 'long.wav');
    const session = new SoundSession();
    const id = await session.addClip(file, '', '');
    expect(() => projectFile(session.doc(), new Map())).toThrow(/32 MiB/);
    const linked = projectFile(session.doc(), new Map([[id, crypto.randomUUID()]]));
    expect(linked.size).toBeLessThan(4096);
    const disk = projectFile(session.doc());
    expect(disk.size).toBeGreaterThan(32 * 1024 * 1024);
    await session.open(disk);
    expect(session.original(id).bytes.length).toBe(bytes.length);
    expect(session.original(id).bytes.at(-1)).toBe(71);
  }, 30000);

  it('filters muted and soloed notes and their disclosures while keeping stem alignment', async () => {
    const s = new SoundSession();
    s.toggle({ ...event, credit: 'Keys' });
    s.toggle({ ...event, instrument: 'bass', credit: 'Bass' });
    s.setTrack({ ...s.track(), solo: true });
    expect(plan(s.doc()).credit).toBe('Keys');
    expect(plan(s.doc(), 'bass').credit).toBe('Bass');
    s.setTrack({ ...s.track(), mute: true });
    expect(plan(s.doc()).credit).toBe('');
    await expect(renderWav(s.doc())).rejects.toThrow(/mute/);
  });

  it('accepts reviewed notes atomically in the current unlocked selection only', () => {
    const s = new SoundSession();
    s.toggle({ ...event, credit: 'Do not send' });
    s.lock();
    s.choose(1, 3);
    const selection = s.selection();
    expect(selection.notes).toEqual([]);
    expect(selection.lockedBars).toEqual([1]);
    const before = s.doc();
    for (const bad of [
      { ...note, bar: 1 },
      { ...note, bar: 4 },
      { ...note, step: 15 },
      { ...note, length: 0 },
      { ...note, pitch: NaN },
      { ...note, velocity: 128 },
      { ...note, credit: 'unexpected' },
      note,
    ]) {
      expect(() => s.accept(selection, [note, bad], 'Approved')).toThrow();
      expect(s.doc()).toBe(before);
    }
    s.accept(selection, [note], 'Approved');
    expect(s.selection().notes).toEqual([note]);
    expect(plan(s.doc()).credit).toContain('Approved');
    expect(() => s.accept(selection, [{ ...note, bar: 3 }], '')).toThrow(/selection changed/);
    s.undo();
    expect(s.doc()).toBe(before);
    expect(plan(s.doc()).credit).not.toContain('Approved');
    s.instrument.set('kit');
    expect(() => s.accept(selection, [note], '')).toThrow(/selection changed/);
  });

  it('keeps locked bars at their timeline positions and resets history on a project switch', () => {
    const s = new SoundSession();
    s.arrange('append');
    s.toggle(event);
    s.lock();
    const locked = s.doc();
    s.arrange('left');
    expect(s.doc()).toBe(locked);
    s.choose(1);
    s.arrange('delete');
    expect(s.doc()).toBe(locked);
    s.choose(5);
    s.lock();
    s.arrange('left');
    expect(s.first()).toBe(1);
    expect(s.bar().notes).toEqual([event]);
    s.reset();
    expect(s.canUndo()).toBe(false);
    expect(s.canRedo()).toBe(false);
  });

  it('bounds project size and rejects foreign fields or incorrect banks before decoding', async () => {
    const { file, decode } = stubAudio();
    const s = new SoundSession();
    await s.addClip(file, '', '');
    const doc = s.doc();
    const stored = JSON.parse(await projectFile(doc).text());
    const open = (value: unknown) => s.open(new File([JSON.stringify(value)], 'bad.json'));
    for (const patch of [
      { url: 'https://example.invalid' },
      { bank: 'other' },
      { bpm: 1 },
      { tracks: [] },
    ]) {
      await expect(open({ ...stored, score: { ...stored.score, ...patch } })).rejects.toThrow();
    }
    await expect(
      open({ ...stored, sources: [{ ...stored.sources[0], bytes: 'https://example.invalid' }] })
    ).rejects.toThrow();
    await expect(readProject({ size: maxProjectBytes + 1 } as File)).rejects.toThrow(/130 MiB/);
    expect(s.doc()).toBe(doc);
    expect(decode).toHaveBeenCalledTimes(1);
    expect(s.canUndo()).toBe(true);
  });

  it('rejects stale imports, invalid trim points, excessive duration and undersized exports', async () => {
    const { file } = stubAudio();
    const s = new SoundSession();
    const pending = s.addClip(file, '', '');
    s.set({ name: 'Changed' });
    await expect(pending).rejects.toThrow(/changed/);
    await s.addClip(file, '', '');
    const doc = s.doc();
    const c = doc.clips[0];
    for (const patch of [
      { to: 0 },
      { from: -1 },
      { start: maxFrames },
      { fadeIn: RATE, fadeOut: 1 },
    ]) {
      s.setClip({ ...c, ...patch });
      expect(s.doc()).toBe(doc);
    }
    s.setClip({ ...c, to: RATE / 10 - 1 });
    await expect(renderWav(s.doc())).rejects.toThrow(/0.1/);
    s.setClip({ ...c, start: maxFrames - RATE });
    expect(duration(s.doc())).toBe(maxFrames);
    expect(() => validateProject({ ...blank(), clips: [c] })).toThrow();
  });
});
