import {
  type Original,
  type Score,
  type SoundProject,
  RATE,
  check,
  fields,
  label,
  maxBytes,
  maxFrames,
  validId,
  validate,
  validateProject,
} from './sound-project';

export { RATE };
export const maxProjectBytes = 32 * 1024 * 1024;
export const sizeIssue =
  'The editable project exceeds 32 MiB. Download a mix or individual stems, or use smaller originals.';

async function decode(bytes: Uint8Array<ArrayBuffer>): Promise<AudioBuffer> {
  check(bytes.length > 0 && bytes.length <= maxBytes, 'Choose a recording up to 96 MiB.');
  const decoder = new OfflineAudioContext(2, 1, RATE);
  // Web Audio detaches its input. Keep the exact source bytes for provenance and later edits.
  const audio = await decoder.decodeAudioData(bytes.slice().buffer).catch(() => null);
  check(
    audio &&
      (audio.numberOfChannels === 1 || audio.numberOfChannels === 2) &&
      audio.sampleRate === RATE &&
      audio.length > 0,
    'Unable to read the recording. Try mono or stereo WAV or MP3.'
  );
  check(audio.length <= maxFrames, 'Use up to 900 seconds of audio.');
  return audio;
}

export async function decodeAudio(file: File) {
  check(file.size <= maxBytes, 'Choose a recording up to 96 MiB.');
  return decode(new Uint8Array(await file.arrayBuffer()));
}

export async function readOriginal(
  file: File,
  credit: string,
  provenance: string
): Promise<Original> {
  check(file.size <= maxBytes, 'Choose a recording up to 96 MiB.');
  check(label(provenance, 2048), 'Keep private source details within 2,048 characters.');
  check(label(credit, 500), 'Keep each credit within 500 characters.');
  const bytes = new Uint8Array(await file.arrayBuffer());
  const audio = await decode(bytes);
  return {
    id: crypto.randomUUID(),
    name: file.name.slice(0, 100),
    credit,
    provenance,
    bytes,
    audio,
  };
}

function base64(bytes: Uint8Array) {
  const chunks: string[] = [];
  for (let i = 0; i < bytes.length; i += 24576)
    chunks.push(btoa(String.fromCharCode(...bytes.subarray(i, i + 24576))));
  return chunks.join('');
}

export function filename(doc: Score) {
  return doc.name.replace(/[^\p{L}\p{N}_ -]+/gu, '').trim() || 'Track';
}

export function fitsProject(doc: SoundProject) {
  // Include the exact JSON overhead without materializing base64 on every edit.
  const { originals, ...score } = doc;
  const sources = originals.map(({ id, name, credit, provenance, audio }) => ({
    id,
    name,
    credit,
    provenance,
    length: audio.length,
    bytes: '',
  }));
  const metadata = new TextEncoder().encode(JSON.stringify({ score, sources })).length;
  return (
    originals.reduce((sum, o) => sum + 4 * Math.ceil(o.bytes.length / 3), metadata) <=
    maxProjectBytes
  );
}

export function projectFile(doc: SoundProject) {
  const { originals, ...score } = doc;
  check(fitsProject(doc), sizeIssue);
  const sources = originals.map(({ id, name, credit, provenance, bytes, audio }) => ({
    id,
    name,
    credit,
    provenance,
    length: audio.length,
    bytes: base64(bytes),
  }));
  const file = new File([JSON.stringify({ score, sources })], filename(doc) + '.ayr-sound.json', {
    type: 'application/json',
  });
  check(file.size <= maxProjectBytes, sizeIssue);
  return file;
}

interface Portable {
  score: Score;
  sources: {
    id: string;
    name: string;
    credit: string;
    provenance: string;
    length: number;
    bytes: string;
  }[];
}

export async function readProject(file: File): Promise<SoundProject> {
  check(file.size <= maxProjectBytes, 'Choose a project up to 32 MiB.');
  let content: Portable;
  try {
    content = JSON.parse(await file.text());
  } catch {
    throw new Error('Open an .ayr-sound.json project.');
  }
  fields(content, 'score sources');
  const { score, sources } = content;
  check(Array.isArray(sources) && sources.length <= 64);
  const ids = new Set<string>();
  let total = 0;
  for (const s of sources) {
    fields(s, 'id name credit provenance length bytes');
    check(
      validId(s.id) &&
        !ids.has(s.id) &&
        label(s.name, 100) &&
        label(s.credit, 500) &&
        label(s.provenance, 2048)
    );
    ids.add(s.id);
    check(Number.isInteger(s.length) && s.length > 0);
    total += s.length;
    check(total <= maxFrames);
    check(
      label(s.bytes, maxProjectBytes) &&
        s.bytes.length % 4 === 0 &&
        !/[^A-Za-z0-9+/=]/.test(s.bytes)
    );
  }
  validate(score, sources);
  const originals: Original[] = [];
  for (const { id, name, credit, provenance, bytes: encoded, length } of sources) {
    const raw = atob(encoded);
    const bytes = new Uint8Array(raw.length);
    for (let i = 0; i < bytes.length; i++) bytes[i] = raw.charCodeAt(i);
    const audio = await decode(bytes);
    check(
      audio.length === length,
      'The recording duration changed. Try reopening with the original browser.'
    );
    originals.push({ id, name, credit, provenance, bytes, audio });
  }
  const doc = { ...score, originals };
  validateProject(doc);
  return doc;
}

export function wavHeader(frames: number, channels: number, rate: number) {
  const header = new ArrayBuffer(44);
  const view = new DataView(header);
  const text = (at: number, s: string) => {
    for (let i = 0; i < s.length; i++) view.setUint8(at + i, s.charCodeAt(i));
  };
  const size = frames * channels * 2;
  text(0, 'RIFF');
  view.setUint32(4, 36 + size, true);
  text(8, 'WAVEfmt ');
  view.setUint32(16, 16, true);
  view.setUint16(20, 1, true);
  view.setUint16(22, channels, true);
  view.setUint32(24, rate, true);
  view.setUint32(28, rate * channels * 2, true);
  view.setUint16(32, channels * 2, true);
  view.setUint16(34, 16, true);
  text(36, 'data');
  view.setUint32(40, size, true);
  return header;
}

export function pcm(channels: Float32Array[]) {
  const data = new ArrayBuffer(channels.length * channels[0].length * 2);
  const view = new DataView(data);
  let offset = 0;
  for (let i = 0; i < channels[0].length; i++) {
    for (const channel of channels) {
      view.setInt16(
        offset,
        Math.max(-32768, Math.min(32767, Math.round(channel[i] * 32768))),
        true
      );
      offset += 2;
    }
  }
  return data;
}

export function wav(buffer: AudioBuffer, name: string): File {
  const count = buffer.numberOfChannels;
  check(count === 1 || count === 2, 'Use mono or stereo audio.');
  const header = wavHeader(buffer.length, count, buffer.sampleRate);
  const data = pcm(Array.from({ length: count }, (_, i) => buffer.getChannelData(i)));
  return new File([header, data], name, { type: 'audio/wav' });
}
