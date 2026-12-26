import { readFileSync } from 'node:fs';
import { strFromU8, unzipSync, zipSync, strToU8 } from 'fflate';
import { describe, expect, it } from 'vitest';
import { edit, problems, write, type Story } from './story';
import { EXAMPLES, STORY_TOOLS, makeBuild, openExample, openStory } from './story-package';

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
