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
export const maxProjectBytes = 130 * 1024 * 1024;
const libraryLimit = 32 * 1024 * 1024;
const libraryIssue =
  'The Library project exceeds 32 MiB. Save recordings in Library first or download a local project.';
export const sizeIssue =
  'The editable project exceeds 130 MiB. Download a mix or individual stems, or use smaller originals.';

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

// Compute once at intake so building a Library manifest remains synchronous.
async function digest(bytes: Uint8Array<ArrayBuffer>) {
  const hash = await crypto.subtle.digest('SHA-256', bytes);
  return Array.from(new Uint8Array(hash), (b) => b.toString(16).padStart(2, '0')).join('');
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
    sha256: await digest(bytes),
    name: file.name.slice(0, 100),
    credit,
    provenance,
    bytes,
    audio,
  };
}

// Keep temporary strings small for long recordings. Each chunk before the last
// contains a whole number of base64 groups, so padding only occurs at the end.
function encode(bytes: Uint8Array) {
  const parts: string[] = [];
  for (let i = 0; i < bytes.length; i += 24576)
    parts.push(btoa(String.fromCharCode(...bytes.subarray(i, i + 24576))));
  return parts;
}
function embeddedSize(encoded: string) {
  return (encoded.length / 4) * 3 - (encoded.endsWith('==') ? 2 : encoded.endsWith('=') ? 1 : 0);
}
function unpack(encoded: string) {
  const bytes = new Uint8Array(embeddedSize(encoded));
  let offset = 0;
  for (let i = 0; i < encoded.length; i += 32768) {
    const segment = atob(encoded.slice(i, i + 32768));
    for (let j = 0; j < segment.length; j++) bytes[offset++] = segment.charCodeAt(j);
  }
  return bytes;
}

export function filename(doc: Score) {
  return doc.name.replace(/[^\p{L}\p{N}_ -]+/gu, '').trim() || 'Track';
}

export type LoadSource = (versionId: string, sourceId: string) => Promise<File>;
type SourceInfo = Pick<Original, 'id' | 'name' | 'credit' | 'provenance'> & { length: number };
interface Reference {
  versionId: string;
  sha256: string;
  size: number;
}
type StoredSource = SourceInfo & ({ bytes: string } | Reference);
interface StoredProject {
  score: Score;
  sources: StoredSource[];
}
const versionIdPattern = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i;

function info({ id, name, credit, provenance, audio }: Original): SourceInfo {
  return { id, name, credit, provenance, length: audio.length };
}

export function fitsProject({ originals, ...score }: SoundProject) {
  const sources = originals.map((o) => ({ ...info(o), bytes: '' }));
  const metadata = new TextEncoder().encode(JSON.stringify({ score, sources })).length;
  return (
    originals.reduce((sum, o) => sum + 4 * Math.ceil(o.bytes.length / 3), metadata) <=
    maxProjectBytes
  );
}

/** Disk files always embed originals. Only an explicit Library save can pin a
 * version. Keep version IDs out of the editable score and decoded sources. */
export function projectFile(doc: SoundProject, references?: Map<string, string>) {
  const { originals, ...score } = doc;
  const parts: BlobPart[] = ['{"score":', JSON.stringify(score), ',"sources":['];
  let embedded = 0;
  for (const [index, o] of originals.entries()) {
    if (index) parts.push(',');
    const versionId = references?.get(o.id);
    if (versionId !== undefined) {
      check(
        versionIdPattern.test(versionId) && o.bytes.length <= libraryLimit,
        'Choose a saved Library recording.'
      );
      parts.push(JSON.stringify({ ...info(o), versionId, sha256: o.sha256, size: o.bytes.length }));
    } else {
      embedded += 4 * Math.ceil(o.bytes.length / 3);
      if (references) check(embedded <= libraryLimit, libraryIssue);
      // Base64 contains no JSON metacharacters. Build the file from parts so
      // large originals never require a second contiguous JSON string.
      parts.push(JSON.stringify(info(o)).slice(0, -1), ',"bytes":"', ...encode(o.bytes), '"}');
    }
  }
  parts.push(']}');
  const file = new File(parts, filename(doc) + '.ayr-sound.json', { type: 'application/json' });
  check(
    file.size <= (references ? libraryLimit : maxProjectBytes),
    references ? libraryIssue : sizeIssue
  );
  return file;
}

function validateSources(sources: StoredSource[], load?: LoadSource) {
  check(Array.isArray(sources) && sources.length <= 64);
  const ids = new Set<string>();
  let frames = 0,
    bytes = 0;
  for (const s of sources) {
    check(s && typeof s === 'object');
    fields(
      s,
      'id name credit provenance length ' + ('bytes' in s ? 'bytes' : 'versionId sha256 size')
    );
    check(
      validId(s.id) &&
        !ids.has(s.id) &&
        label(s.name, 100) &&
        label(s.credit, 500) &&
        label(s.provenance, 2048)
    );
    ids.add(s.id);
    check(Number.isInteger(s.length) && s.length > 0);
    frames += s.length;
    check(frames <= maxFrames);
    if ('bytes' in s) {
      check(
        label(s.bytes, maxProjectBytes) &&
          s.bytes.length > 0 &&
          s.bytes.length % 4 === 0 &&
          /^[A-Za-z0-9+/]+={0,2}$/.test(s.bytes)
      );
      bytes += embeddedSize(s.bytes);
    } else {
      check(load, 'Open the linked project from Library or choose a self-contained local project.');
      check(
        typeof s.versionId === 'string' &&
          versionIdPattern.test(s.versionId) &&
          typeof s.sha256 === 'string' &&
          /^[a-f0-9]{64}$/.test(s.sha256)
      );
      check(Number.isInteger(s.size) && s.size > 0 && s.size <= libraryLimit);
      bytes += s.size;
    }
    check(bytes <= maxBytes, 'Use up to 96 MiB of original audio.');
  }
}

async function sourceBytes(source: StoredSource, load?: LoadSource) {
  if ('bytes' in source) return unpack(source.bytes);
  check(load);
  const file = await load(source.versionId, source.id);
  check(file.size === source.size, 'The saved recording size changed.');
  return new Uint8Array(await file.arrayBuffer());
}

export async function readProject(file: File, load?: LoadSource): Promise<SoundProject> {
  check(
    file.size <= (load ? libraryLimit : maxProjectBytes),
    load ? libraryIssue : 'Choose a project up to 130 MiB.'
  );
  let content: StoredProject;
  try {
    content = JSON.parse(await file.text());
  } catch {
    throw new Error('Open an .ayr-sound.json project.');
  }
  fields(content, 'score sources');
  const { score, sources } = content;
  validateSources(sources, load);
  validate(score, sources);
  const originals: Original[] = [];
  for (const source of sources) {
    const { id, name, credit, provenance, length } = source;
    const bytes = await sourceBytes(source, load);
    const sha256 = await digest(bytes);
    if ('versionId' in source)
      check(sha256 === source.sha256, 'The saved recording could not be verified.');
    const audio = await decode(bytes);
    check(
      audio.length === length,
      'The recording duration changed. Try reopening with the original browser.'
    );
    originals.push({ id, name, credit, provenance, sha256, bytes, audio });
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
