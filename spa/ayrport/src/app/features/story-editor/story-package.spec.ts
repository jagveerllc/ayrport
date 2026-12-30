import { readFileSync } from 'node:fs';
import { strFromU8, unzipSync, zipSync, strToU8 } from 'fflate';
import { describe, expect, it } from 'vitest';
import { edit, problems, write, type Story } from './story';
import {
  EXAMPLES,
  STORY_TOOLS,
  importStory,
  makeBuild,
  openExample,
  openStory,
} from './story-package';

const tools = new Uint8Array(readFileSync(`public/${STORY_TOOLS}`));
/** The Story tools' test reads the same file, so both make the same package and refuse the same stories. */
const shared = JSON.parse(readFileSync('../../test/fixtures/story-package.json', 'utf8')) as {
  story: Story;
  files: string[];
  manifest: object;
  page: string[];
  cases: { name: string; valid: boolean; scenes?: Record<string, object>; excerpt?: object }[];
};
const files = new Map([
  ['art/door.svg', new Blob(['<svg/>'], { type: 'image/svg+xml' })],
  ['audio/hall.mp3', new Blob(['ID3'], { type: 'audio/mpeg' })],
  ['art/unused.png', new Blob(['old'])],
]);

async function unpack(file: File): Promise<Record<string, Uint8Array>> {
  return unzipSync(new Uint8Array(await file.arrayBuffer()));
}

describe('a build of a story', () => {
  it('is the package the Story tools make', async () => {
    const file = await makeBuild({ story: shared.story, files }, tools);
    const build = await unpack(file);

    expect(file.name).toBe('the-door.zip');
    expect(Object.keys(build).sort()).toEqual(shared.files);
    expect(JSON.parse(strFromU8(build['ayrport-game.json']))).toEqual(shared.manifest);
    expect(strFromU8(build['index.html'])).toBe(shared.page.join('\n'));
    expect(JSON.parse(strFromU8(build['story.json']))).toEqual(shared.story);
    expect(strFromU8(build['art/door.svg'])).toBe('<svg/>');
  });

  it('opens again as the same story', async () => {
    const build = await makeBuild({ story: shared.story, files }, tools);
    const opened = openStory(new Uint8Array(await build.arrayBuffer()))!;

    expect(write(edit(opened.story))).toEqual(shared.story);
    expect([...opened.files.keys()].sort()).toEqual(['art/door.svg', 'audio/hall.mp3']);
    expect(opened.files.get('audio/hall.mp3')!.type).toBe('audio/mpeg');
    const imported = await importStory(
      new Uint8Array(await build.arrayBuffer()),
      async () => tools
    );
    expect(imported?.changesReader).toBe(false);
  });

  it('detects added and modified reader files without running or rebuilding them', async () => {
    const original = await unpack(await makeBuild({ story: shared.story, files }, tools));
    const changed = strToU8('throw new Error("untrusted reader")');
    for (const path of [
      'reader/reader.js',
      'reader/reader.css',
      'reader/fonts/custom.woff2',
      'index.html',
      'custom.js',
      'art/art.js',
    ]) {
      const zip = zipSync({ ...original, [path]: changed }, { level: 0 });
      const imported = await importStory(zip, async () => tools);
      expect(imported?.changesReader, path).toBe(true);
      const copy = await unpack(await makeBuild(imported!, tools));
      expect(copy[path]).toEqual(original[path]);
      expect(strFromU8(unzipSync(zip)[path])).toBe(strFromU8(changed));
    }
  });

  it('warns if the installed reader is unavailable for comparison', async () => {
    const original = await makeBuild({ story: shared.story, files }, tools);
    const imported = await importStory(new Uint8Array(await original.arrayBuffer()), async () => {
      throw new Error('unavailable');
    });
    expect(imported?.changesReader).toBe(true);
  });

  it.each(shared.cases)('agrees with the Story tools about $name', ({ valid, scenes, excerpt }) => {
    const changed = shared.story.scenes.map((scene) =>
      Object.fromEntries(
        Object.entries({ ...scene, ...scenes?.[scene.id] }).filter(([, value]) => value !== null)
      )
    ) as unknown as Story['scenes'];
    const story = {
      ...shared.story,
      scenes: changed,
      excerpts: [{ ...shared.story.excerpts![0], ...excerpt }],
    };

    const found = problems(edit(story), new Set(files.keys())).map((problem) => problem.text);

    expect(found.length === 0, found.join('\n')).toBe(valid);
  });

  it.each(EXAMPLES)('starts from the example of $name', async ({ key }) => {
    const example = openExample(tools, key)!;
    const story = edit(example.story);

    expect(problems(story, new Set(example.files.keys()))).toEqual([]);
    expect(write(story).scenes).toEqual(example.story.scenes);
    const build = await unpack(await makeBuild({ ...example, story: write(story) }, tools));
    expect(Object.keys(build)).toContain(example.story.scenes[0].image);
  });

  it('opens nothing that isn’t a story of the tools', () => {
    const pack = (story: unknown) => zipSync({ 'story.json': strToU8(JSON.stringify(story)) });

    expect(openStory(new Uint8Array([1, 2, 3]))).toBeNull();
    expect(openStory(zipSync({ 'index.html': strToU8('<p>Mine</p>') }))).toBeNull();
    expect(openStory(pack({ ...shared.story, formatVersion: 2 }))).toBeNull();
    expect(openStory(pack({ ...shared.story, scenes: [] }))).toBeNull();
    expect(openStory(pack({ ...shared.story, scenes: [{ id: 'a' }] }))).toBeNull();
    const twice = [shared.story.scenes[3], shared.story.scenes[3]];
    expect(openStory(pack({ ...shared.story, scenes: twice }))).toBeNull();
  });
});

describe('a paid story’s standalone readers', () => {
  const opening = {
    slug: 'the-opening',
    title: 'The opening',
    scenes: ['door'],
    durationSeconds: 10,
    routeId: 'porch',
  };
  const privateFiles = new Map([
    ...files,
    ['art/secret.webp', new Blob(['hidden image bytes'])],
    ['audio/secret.mp3', new Blob(['hidden sound bytes'])],
    ['art/art.js', new Blob(['hidden script'])],
    ['art/art.css', new Blob(['hidden style'])],
    ['audio/audio.js', new Blob(['hidden audio code'])],
  ]);
  const [door, hall, porch, end] = shared.story.scenes;
  const story: Story = {
    ...shared.story,
    direction: 'rtl',
    migrations: { 'old-secret': 'porch' },
    assets: ['art/art.js', 'art/art.css', 'audio/audio.js'],
    scenes: [
      { ...door, paragraphCueSeconds: [0, 4] },
      hall,
      { ...porch, image: 'art/secret.webp', audio: 'audio/secret.mp3' },
      { ...end, chapterId: 'porch' },
    ],
    excerpts: [opening, ...shared.story.excerpts!],
  };

  it.each(EXAMPLES)('builds a separate reader for the $name example', async ({ key }) => {
    const example = openExample(tools, key)!;
    const build = await unpack(await makeBuild(example, tools, true));
    for (const excerpt of example.story.excerpts!) {
      const sample = JSON.parse(strFromU8(build[`excerpts/${excerpt.slug}/story.json`])) as Story;
      expect(sample.scenes.map((scene) => scene.id)).toEqual(excerpt.scenes);
    }
  });

  it('leaves the full work, original continuation and imports intact', async () => {
    const file = await makeBuild({ story, files: privateFiles }, tools, true);
    const zip = new Uint8Array(await file.arrayBuffer());
    const root = openStory(zip)!;
    const imported = await importStory(zip, async () => tools);
    expect(imported?.changesReader).toBe(false);
    expect(root.story).toEqual(story);
    expect([...root.files.keys()].sort()).toEqual(
      [...privateFiles.keys()].filter((name) => name !== 'art/unused.png').sort()
    );
    const build = unzipSync(zip);
    const custom = zipSync(
      { ...build, 'excerpts/the-opening/reader/reader.js': strToU8('custom') },
      { level: 0 }
    );
    expect((await importStory(custom, async () => tools))?.changesReader).toBe(true);
    expect(strFromU8(build['index.html'])).toContain('The rain stops.');
    expect(JSON.parse(strFromU8(build['ayrport-game.json'])).story.excerpts[0].routeId).toBe(
      'porch'
    );
  });

  it('exposes only approved scenes and their media via HTML, JSON and direct files', async () => {
    const build = await unpack(await makeBuild({ story, files: privateFiles }, tools, true));
    for (const excerpt of story.excerpts!) {
      const prefix = `excerpts/${excerpt.slug}/`;
      const sample = Object.fromEntries(
        Object.entries(build)
          .filter(([path]) => path.startsWith(prefix))
          .map(([path, data]) => [path.slice(prefix.length), data])
      );
      const first = excerpt === opening;
      const html = strFromU8(sample['index.html']);
      const json = JSON.parse(strFromU8(sample['story.json'])) as Story;
      const document = new DOMParser().parseFromString(html, 'text/html');
      expect(JSON.parse(document.getElementById('story-data')!.textContent!)).toEqual(json);
      expect(json.start).toBe(excerpt.scenes[0]);
      expect(json.direction).toBe('rtl');
      expect(json.scenes.map(({ id }) => id)).toEqual(excerpt.scenes);
      expect(json.excerpts).toEqual([{ ...excerpt, routeId: excerpt.scenes.at(-1) }]);
      for (const element of document.querySelectorAll('script[src],link[rel="stylesheet"]'))
        expect(Object.keys(sample)).toContain(
          element.getAttribute('src') ?? element.getAttribute('href')
        );
      expect(Object.keys(sample).filter((name) => /^(art|audio)\//.test(name))).toEqual([
        first ? 'art/door.svg' : 'audio/hall.mp3',
      ]);
      expect('reader/narration.js' in sample).toBe(!first);
      expect('ayrport-game.json' in sample).toBe(false);
      expect(json.scenes.at(-1)?.next).toBeUndefined();
      if (first) {
        expect(json.scenes[0].paragraphCueSeconds).toEqual([0, 4]);
        expect(html).not.toMatch(/hall|Dust and coats|A clock ticks/);
      } else {
        expect(json.scenes[0].next).toBe('end');
        expect(html).not.toMatch(/the-opening|Rain. A door|Light, and birds/);
      }
      expect(html).not.toMatch(/porch|The rain stops|old-secret|choices|variants|Wait|Go in/);
      for (const [name, content] of Object.entries(sample)) {
        expect(name).not.toContain('secret');
        expect(new TextDecoder().decode(content)).not.toMatch(
          /hidden (image|sound|script|style|audio)|The rain stops/
        );
      }
    }
  });

  it('ends a linear sample before a locked scene and strips extensions from imported data', async () => {
    const scene = {
      ...hall,
      notes: 'private plan',
      text: ['</script>Read aloud.'],
      interaction: { label: 'Read', reveal: 'A note', atSeconds: 2, notes: 'private plan' },
      hotspots: [{ id: 'note', label: 'Note', text: 'Folded.', file: 'private plan' }],
    };
    const edited = {
      ...story,
      scenes: [door, scene, porch, end],
      excerpts: [{ ...opening, scenes: ['hall'], routeId: 'end' }],
    };
    const build = await unpack(
      await makeBuild({ story: edited, files: privateFiles }, tools, true)
    );
    const html = strFromU8(build['excerpts/the-opening/index.html']);
    expect(html).not.toMatch(/"end"|private plan|<\/script>Read/);
    expect(html).toContain('Folded.');
    expect(html).toContain('A note');
  });

  it.each([
    { ...story, excerpts: [] },
    { ...story, excerpts: [opening, opening] },
    { ...story, excerpts: [{ ...opening, slug: '../other' }] },
    { ...story, excerpts: [{ ...opening, scenes: ['missing'] }] },
    { ...story, excerpts: [{ ...opening, scenes: ['door', 'hall'], durationSeconds: 20 }] },
    { ...story, excerpts: [{ ...opening, scenes: ['door', 'door'], durationSeconds: 20 }] },
    { ...story, excerpts: [{ ...opening, durationSeconds: 121 }] },
    { ...story, scenes: [{ ...door, image: 'art/art.js' }, hall, porch, end] },
    { ...story, scenes: [{ ...door, paragraphCueSeconds: [0, 10] }, hall, porch, end] },
    { ...story, scenes: [{ ...door, paragraphCueSeconds: [1, 2] }, hall, porch, end] },
    { ...story, scenes: [{ ...door, paragraphCueSeconds: [0, 0] }, hall, porch, end] },
    {
      ...story,
      scenes: [
        { ...door, hotspots: [{ id: 'secret', label: 'a', text: { secret: 'hidden' } }] },
        hall,
        porch,
        end,
      ],
    },
    { ...story, assets: ['excerpts/the-opening/hidden.txt'] },
    { ...story, excerpts: [...story.excerpts!, { ...opening, slug: 'more', scenes: ['porch'] }] },
  ])('rejects unsafe, missing and inconsistent selections (#%#)', async (invalid) => {
    const injected = new Map(privateFiles).set(
      'excerpts/the-opening/hidden.txt',
      new Blob(['hidden'])
    );
    await expect(makeBuild({ story: invalid, files: injected }, tools, true)).rejects.toThrow();
  });
});
