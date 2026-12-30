import { decodeAudio, RATE, wav } from '../sound-editor/sound-files';
import type { MediaJob } from '../studio-media/job-client';
import { mp3 } from '../studio-media/mp3';
import { StoryError, type EditedScene, type Story } from './story';

/** Private draft data. The reader gets only the mix, scene text, cues and captions. */
export interface Take {
  path: string;
  name: string;
  credit: string;
  consentAt: string;
  evidence?: MediaJob;
  versionId?: string;
  transcript: string;
  /** Stable paragraph bookmark. Absent for a whole scene or sound effect. */
  paragraph?: string;
  effect?: { start: number; level: number; caption: string };
}

export interface Narration {
  takes: Take[];
  /** Editing a take clears this. A new reviewed mix must then be attached. */
  mixedSeconds?: number;
}

/** Editing a take retires the previously rendered audio, including after the final removal. */
export function editTakes(scene: EditedScene, takes: Take[]): Partial<EditedScene> {
  return {
    narration: takes.length ? { takes } : undefined,
    ...(scene.narration?.mixedSeconds
      ? { audio: undefined, paragraphCueSeconds: undefined, captions: '' }
      : {}),
  };
}

export function transcript(scene: EditedScene) {
  return scene.text
    .split(/\n\s*\n/)
    .map((line) => line.trim())
    .filter(Boolean)
    .map((text, i) => ({ text, id: scene.paragraphIds?.[i] ?? 'p-' + (i + 1) }));
}

/** Keep effects independent. A whole-scene reading and separate paragraph
 * readings are mutually exclusive, so the same words cannot play twice. */
export function replaceTake(takes: Take[], next: Take): Take[] {
  if (next.effect) return [...takes, next];
  return [
    ...takes.filter(
      (t) => t.effect || (next.paragraph && t.paragraph && t.paragraph !== next.paragraph)
    ),
    next,
  ];
}

export function orderedVoices(scene: EditedScene): Take[] {
  const lines = transcript(scene);
  const voices = scene.narration?.takes.filter((t) => !t.effect) ?? [];
  if (!lines.length) throw new StoryError('Write the scene transcript before mixing.');
  if (voices.length === 1 && !voices[0].paragraph) return voices;
  const ordered = lines.map((line) => voices.find((t) => t.paragraph === line.id));
  if (ordered.some((t) => !t) || voices.length !== lines.length)
    throw new StoryError('Add a take for each paragraph and remove takes for deleted paragraphs.');
  return ordered as Take[];
}

/** Smoothly lower the effects bus during speech, leaving room for the voice. */
export function duck(speech: Float32Array, effects: Float32Array, rate: number) {
  const attack = 1 / (rate * 0.008);
  const release = 1 / (rate * 0.22);
  let envelope = 0;
  for (let i = 0; i < speech.length; i++) {
    envelope =
      Math.abs(speech[i]) > 0.015
        ? Math.min(1, envelope + attack)
        : Math.max(0, envelope - release);
    speech[i] = Math.max(
      -1,
      Math.min(1, speech[i] * 0.85 + (effects[i] ?? 0) * (1 - 0.8 * envelope))
    );
  }
}

/** Grow each mono bus with the material instead of reserving 15 minutes per scene. */
class Bus {
  data = new Float32Array(0);
  length = 0;

  add(start: number, audio: AudioBuffer, level: number) {
    const end = start + audio.length;
    const limit = RATE * 900;
    if (end > limit) throw new StoryError('Keep the mix under 900 seconds.');
    if (end > this.data.length) {
      const next = new Float32Array(Math.min(limit, Math.max(end, this.data.length * 2)));
      next.set(this.data);
      this.data = next;
    }
    for (let n = 0; n < audio.numberOfChannels; n++) {
      const samples = audio.getChannelData(n);
      const gain = level / audio.numberOfChannels;
      for (let i = 0; i < samples.length; i++) this.data[start + i] += samples[i] * gain;
    }
    this.length = Math.max(end, this.length);
    return end;
  }
}

export async function mixScene(scene: EditedScene, files: ReadonlyMap<string, Blob>) {
  const voices = orderedVoices(scene);
  const sounds = scene.narration!.takes.filter((t) => t.effect);
  const audio = async (take: Take) => {
    const file = files.get(take.path);
    if (
      !file ||
      !take.credit.trim() ||
      !take.consentAt ||
      !/^takes\/[0-9a-f-]+\.bin$/.test(take.path)
    )
      throw new StoryError('Replace the missing or uncredited take.');
    return decodeAudio(new File([file], take.name));
  };
  // Decode one source at a time. Do not keep every recording resident.
  const speech = new Bus();
  const effects = new Bus();
  const cues: number[] = [];
  for (const voice of voices) {
    cues.push(speech.length / RATE);
    speech.add(speech.length, await audio(voice), 1);
  }
  if (!voices[0].paragraph) {
    const lines = transcript(scene);
    // Starting estimates only. Review the actual cues against the audition.
    for (let i = 1; i < lines.length; i++) cues.push((i * speech.length) / (RATE * lines.length));
  }
  const captions: string[] = [];
  for (const sound of sounds) {
    const { start, level, caption } = sound.effect!;
    if (!(
      Number.isFinite(start) &&
      start >= 0 &&
      start < 900 &&
      Number.isFinite(level) &&
      level >= 0 &&
      level <= 1 &&
      caption.trim() &&
      !/[\r\n]/.test(caption)
    ))
      throw new StoryError('Give each effect a start time, level and one-line sound caption.');
    const end = effects.add(Math.round(start * RATE), await audio(sound), level);
    captions.push('[' + start + '–' + Number((end / RATE).toFixed(3)) + ' s] ' + caption.trim());
  }
  const length = Math.max(speech.length, effects.length);
  if (length < RATE / 10) throw new StoryError('Record at least 0.1 seconds.');
  const output = new AudioBuffer({ length, sampleRate: RATE, numberOfChannels: 1 });
  const data = output.getChannelData(0);
  data.set(speech.data.subarray(0, speech.length));
  duck(data, effects.data, RATE);
  const file = await mp3(wav(output, 'narration.wav'));
  const measured = (await decodeAudio(file)).duration;
  return {
    file,
    measured,
    cues: cues.map((n) => Number(n.toFixed(5))),
    captions: captions.join('\n'),
  };
}

/** Re-measure even imported and reopened MP3s. Editing the scene duration
 * must never shorten a paid excerpt on paper while exposing a longer file. */
export async function verifyNarration(story: Story, files: ReadonlyMap<string, Blob>) {
  const seconds = new Map<string, number>();
  for (const scene of story.scenes) {
    if (!scene.audio) continue;
    const file = files.get(scene.audio);
    if (!file || !/^audio\/[A-Za-z0-9_-]+\.mp3$/.test(scene.audio))
      throw new StoryError('Choose an MP3 in this story.');
    if (!seconds.has(scene.audio)) {
      try {
        const audio = await decodeAudio(new File([file], scene.audio));
        seconds.set(scene.audio, audio.duration);
      } catch {
        throw new StoryError('Replace the unreadable audio in “' + scene.title + '”.');
      }
    }
    const duration = seconds.get(scene.audio)!;
    if (duration > scene.durationSeconds || scene.paragraphCueSeconds?.some((c) => c >= duration))
      throw new StoryError(
        'Check the length and cues in “' +
          scene.title +
          '”. Its sound lasts ' +
          duration.toFixed(3) +
          ' seconds.'
      );
  }
}
