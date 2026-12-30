import { readFileSync } from 'node:fs';
import { strFromU8, unzipSync } from 'fflate';
import { describe, expect, it, vi } from 'vitest';
import {
  editTakes,
  duck,
  orderedVoices,
  replaceTake,
  verifyNarration,
  type Take,
} from './narration';
import { draftFiles, edit, problems, revisedScene, write, type Story } from './story';
import { makeBuild, STORY_TOOLS } from './story-package';

const voice: Take = {
  path: 'takes/abc.bin',
  name: 'my-reading.wav',
  credit: 'Private rights note',
  consentAt: '2026-01-03',
  transcript: 'Opening',
  paragraph: 'p-1',
};
const second = { ...voice, path: 'takes/def.bin', paragraph: 'p-2', transcript: 'Second' };
const scene = {
  id: 'open',
  title: 'Start',
  description: 'Start',
  durationSeconds: 3,
  text: ['Opening', 'Second'],
  audio: 'audio/open.mp3',
  paragraphCueSeconds: [0, 1],
};
const project: Story = {
  formatVersion: 1,
  id: 'reading',
  title: 'A reading',
  language: 'en',
  start: 'open',
  scenes: [
    {
      ...scene,
      choices: [
        { id: 'go-left', label: 'Left', next: 'left' },
        { id: 'go-right', label: 'Right', next: 'right' },
      ],
    },
    { ...scene, id: 'left', audio: 'audio/left.mp3' },
    { ...scene, id: 'right', audio: 'audio/right.mp3' },
  ],
  excerpts: [
    { slug: 'start', title: 'Start', scenes: ['open'], durationSeconds: 3, routeId: 'open' },
  ],
};
const files = new Map([
  ['audio/open.mp3', new Blob([new Uint8Array(21)])],
  ['audio/left.mp3', new Blob(['Left recording'])],
  ['audio/right.mp3', new Blob(['Right recording'])],
  [voice.path, new Blob(['private original'])],
  [second.path, new Blob(['private second'])],
]);
function draft() {
  const story = edit(project);
  story.scenes[0].narration = { takes: [second, voice], mixedSeconds: 2.1 };
  return story;
}

describe('story narration', () => {
  it('orders by stable bookmarks and replaces only the chosen paragraph', () => {
    const open = draft().scenes[0];
    expect(orderedVoices(open)).toEqual([voice, second]);
    const updated = { ...second, credit: 'Updated' };
    expect(replaceTake([voice, second], updated)).toEqual([voice, updated]);
    expect(orderedVoices(revisedScene(open, 'Second\n\nOpening'))).toEqual([second, voice]);
    expect(() => orderedVoices(revisedScene(open, 'Opening'))).toThrow('deleted paragraphs');
  });
  it('requires review of changed transcripts and cues before the real end', () => {
    const story = draft();
    expect(problems(story, files)).toEqual([]);
    story.scenes[0] = revisedScene(story.scenes[0], 'Opening changed.\n\nSecond');
    expect(problems(story, files)[0].text).toContain('review');
    story.scenes[0].reviewParagraphs = undefined;
    story.scenes[0].paragraphCueSeconds = [0, 2.1];
    expect(problems(story, files)[0].text).toContain('fit the recorded sound');
  });
  it('measures imported sounds before publishing, including a shortened excerpt', async ({
    onTestFinished,
  }) => {
    vi.stubGlobal(
      'OfflineAudioContext',
      class {
        async decodeAudioData(bytes: ArrayBuffer) {
          return {
            sampleRate: 44100,
            numberOfChannels: 1,
            length: bytes.byteLength * 4410,
            duration: bytes.byteLength / 10,
          };
        }
      }
    );
    onTestFinished(() => {
      vi.unstubAllGlobals();
    });
    await verifyNarration(project, files);
    const longer = new Map(files).set(scene.audio, new Blob([new Uint8Array(1201)]));
    await expect(verifyNarration(project, longer)).rejects.toThrow('120.100');
  });
  it('ducks effects only during speech and recovers gradually', () => {
    const speech = new Float32Array(1000);
    const effects = new Float32Array(1000).fill(0.5);
    speech.fill(0.2, 100, 500);
    duck(speech, effects, 1000);
    expect(speech[0]).toBeCloseTo(0.5);
    expect(speech[120]).toBeCloseTo(0.27);
    expect(speech[500]).toBeLessThan(speech[620]);
    expect(speech[900]).toBeCloseTo(0.5);
  });
  it('retains takes only in the private draft and gives each branch local media', async () => {
    const story = draft();
    expect(draftFiles(story)).toEqual(new Set(files.keys()));
    const tools = new Uint8Array(readFileSync('public/' + STORY_TOOLS));
    const file = await makeBuild({ story: write(story), files }, tools, true);
    const zip = unzipSync(new Uint8Array(await file.arrayBuffer()));
    expect(JSON.parse(strFromU8(zip['story.json'])).scenes[0]).not.toHaveProperty('narration');
    expect(zip[voice.path]).toBeUndefined();
    expect(zip['reader/narration.js']).toBeDefined();
    expect(strFromU8(zip['audio/left.mp3'])).toBe('Left recording');
    expect(strFromU8(zip['audio/right.mp3'])).toBe('Right recording');
    expect(zip['excerpts/start/audio/open.mp3']).toBeDefined();
    expect(zip['excerpts/start/audio/left.mp3']).toBeUndefined();
    expect(zip['excerpts/start/audio/right.mp3']).toBeUndefined();
    expect(zip['excerpts/start/reader/narration.js']).toBeDefined();
  });
});

it('retires the rendered mix and its cues even when the final take is removed', () => {
  const before = {
    ...edit(project).scenes[0],
    text: 'Opening',
    narration: { takes: [voice], mixedSeconds: 2 },
  };
  const after = { ...before, ...editTakes(before, []) };
  expect(after.audio).toBeUndefined();
  expect(after.paragraphCueSeconds).toBeUndefined();
  expect(after.narration).toBeUndefined();
});
