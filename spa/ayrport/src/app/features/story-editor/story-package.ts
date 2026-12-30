import { unzipSync, zipSync, type UnzipFileInfo } from 'fflate';
import { isStory, storyFiles, type Story } from './story';

/** What a story is made of: its text, and its pictures and sounds by their path in the package. */
export interface StoryProject {
  story: Story;
  files: ReadonlyMap<string, Blob>;
}

/** The Story tools as the Studio offers them for download: the reader and the examples. */
export const STORY_TOOLS = 'sdk/ayrport-stories.zip';

/** The examples in the tools, by the names of their folders. */
export const EXAMPLES: readonly { key: string; name: string }[] = [
  { key: 'illustrated-story', name: 'Illustrated story' },
  { key: 'motion-comic', name: 'Motion comic' },
  { key: 'interactive-fiction', name: 'Interactive fiction' },
  { key: 'living-storybook', name: 'Living storybook' },
  { key: 'cinematic-short', name: 'Cinematic short' },
  { key: 'interactive-documentary', name: 'Interactive documentary' },
];

/** The media type of a file by its name, or nothing. */
export const typeOf = (path: string): string => TYPES[path.split('.').pop()!] ?? '';

const TYPES: Record<string, string> = {
  svg: 'image/svg+xml',
  png: 'image/png',
  webp: 'image/webp',
  jpg: 'image/jpeg',
  mp3: 'audio/mpeg',
};
const ASSET = /^(art|audio)\/[a-zA-Z0-9_-]+\.[a-z0-9]+$/;

/** The story in a build or a folder of the tools. Null when nothing there is one this editor can open. */
export function openStory(zip: Uint8Array, folder = ''): StoryProject | null {
  const wanted = ({ name }: UnzipFileInfo) =>
    name === `${folder}story.json` ||
    (name.startsWith(folder) && ASSET.test(name.slice(folder.length)));
  try {
    const found = unzipSync(zip, { filter: wanted });
    const text = found[`${folder}story.json`];
    const story: unknown = text && JSON.parse(new TextDecoder().decode(text));
    if (!isStory(story)) return null;
    const files = Object.entries(found)
      .map(([name, content]): [string, Uint8Array] => [name.slice(folder.length), content])
      .filter(([name]) => ASSET.test(name));
    return {
      story,
      files: new Map(
        files.map(([name, content]) => [
          name,
          new Blob([content as BlobPart], { type: typeOf(name) }),
        ])
      ),
    };
  } catch {
    return null;
  }
}

export const openExample = (tools: Uint8Array, example: string): StoryProject | null =>
  openStory(tools, `sdk/stories/templates/${example}/`);

/**
 * The build of a story, ready to upload. It holds what `load()` in `sdk/stories/story.py` puts in one:
 * `test/fixtures/story-package.json` has a story and the files both must make of it.
 */
export async function makeBuild(project: StoryProject, tools: Uint8Array): Promise<File> {
  const { story, files } = project;
  const encode = (value: string) => new TextEncoder().encode(value);
  const build: Record<string, Uint8Array> = {
    'story.json': encode(JSON.stringify(story)),
    'ayrport-game.json': encode(JSON.stringify(manifest(story))),
  };
  const used = storyFiles(story);
  for (const name of used) {
    const file = files.get(name);
    if (!file) throw new Error(`The file ${name} is missing.`);
    build[name] = new Uint8Array(await file.arrayBuffer());
  }

  const kit = unzipSync(tools);
  const narrated = story.scenes.some((scene) => scene.audio) && !used.has('audio/audio.js');
  for (const [name, content] of Object.entries(kit)) {
    const path = name.replace(/^sdk\/(stories\/|javascript\/)?/, '');
    if (
      /^(LICENSE|NOTICE|ayrport\.v2\.js|bridge\/bridge\.js|reader\/(reader\.(js|css)|fonts\/.+))$/.test(
        path
      ) ||
      (narrated && path === 'reader/narration.js')
    )
      build[path] = content;
  }
  build['index.html'] = encode(
    page(
      story,
      new TextDecoder().decode(kit['sdk/stories/index.html']),
      new Set(Object.keys(build))
    )
  );
  // Nothing is compressed: the pictures and sounds already are, and the rest is small.
  return new File([zipSync(build, { level: 0 }) as BlobPart], `${story.id}.zip`, {
    type: 'application/zip',
  });
}

function manifest(story: Story): object {
  const excerpts = (story.excerpts ?? []).map(({ scenes: _, ...excerpt }) => excerpt);
  return {
    schemaVersion: 2,
    runtime: 'web',
    entrypoint: 'index.html',
    engine: 'ayrport-stories',
    story: {
      version: 1,
      routes: [...new Set([story.start, ...excerpts.map((excerpt) => excerpt.routeId)])],
      excerpts,
    },
  };
}

const ENTITIES: Record<string, string> = {
  '&': '&amp;',
  '<': '&lt;',
  '>': '&gt;',
  '"': '&quot;',
  "'": '&#x27;',
};
const STYLES = ['reader/reader.css', 'art/art.css'];
const SCRIPTS = [
  'ayrport.v2.js',
  'bridge/bridge.js',
  'art/art.js',
  'audio/audio.js',
  'reader/narration.js',
  'reader/reader.js',
];

function page(story: Story, template: string, files: ReadonlySet<string>): string {
  const escape = (text: string) => text.replace(/[&<>"']/g, (sign) => ENTITIES[sign]);
  const values: Record<string, string> = {
    title: escape(story.title),
    language: escape(story.language),
    styles: STYLES.filter((path) => files.has(path))
      .map((path) => `<link rel="stylesheet" href="${path}">`)
      .join('\n  '),
    scripts: SCRIPTS.filter((path) => files.has(path))
      .map((path) => `<script src="${path}"></script>`)
      .join('\n  '),
    data: JSON.stringify(story).replace(/</g, '\\u003c'),
    credits: '',
  };
  return template.replace(/\$([a-z]+)/g, (_, name: string) => values[name]);
}
