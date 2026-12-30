import { unzipSync, zipSync, type UnzipFileInfo } from 'fflate';
import { isStory, storyFiles, StoryError, type Scene, type Story } from './story';

/** What a story is made of: its text, and its pictures and sounds by their path in the package. */
export interface StoryProject {
  story: Story;
  files: ReadonlyMap<string, Blob>;
}

export interface ImportedStory extends StoryProject {
  /** A Studio build would replace or omit code from the saved reader. */
  changesReader: boolean;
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

/** Inspect uploaded code as bytes only. Declared art and sound hooks round-trip as assets. */
export async function importStory(
  zip: Uint8Array,
  tools: () => Promise<Uint8Array>
): Promise<ImportedStory | null> {
  const project = openStory(zip);
  if (!project) return null;
  const { story } = project;
  const used = storyFiles(story);
  const code = unzipSync(zip, {
    filter: ({ name }) =>
      !name.endsWith('/') &&
      (/(?:^|\/)reader\//.test(name) || /\.(?:html?|[cm]?js|css|wasm)$/i.test(name)) &&
      !(used.has(name) && ASSET.test(name)),
  });
  const paths = Object.keys(code);
  if (!paths.length) return { ...project, changesReader: false };
  // A different layout already tells us the reader won't round-trip.
  if (!code['index.html'] || !code['reader/reader.js']) return { ...project, changesReader: true };
  try {
    const kit = unzipSync(await tools());
    const expected = readerFiles(story, kit);
    if (paths.some((path) => path.startsWith('excerpts/'))) {
      for (const [slug, sample] of standaloneExcerpts(story)) {
        for (const [path, content] of Object.entries(readerFiles(sample, kit)))
          expected[`excerpts/${slug}/${path}`] = content;
      }
    }
    const changesReader = paths.some((path) => {
      const original = code[path];
      const rebuilt = expected[path];
      return original.length !== rebuilt?.length || original.some((byte, i) => byte !== rebuilt[i]);
    });
    return { ...project, changesReader };
  } catch {
    // A missing SDK or unsupported excerpt must never imply that a rebuild is lossless.
    return { ...project, changesReader: true };
  }
}

/**
 * The build of a story, ready to upload. It holds what `load()` in `sdk/stories/story.py` puts in one:
 * `test/fixtures/story-package.json` has a story and the files both must make of it.
 */
export async function makeBuild(
  project: StoryProject,
  tools: Uint8Array,
  paid = false
): Promise<File> {
  const { story, files } = project;
  const excerpts = paid ? standaloneExcerpts(story) : new Map<string, Story>();
  const assets = new Map<string, Uint8Array>();
  for (const name of storyFiles(story)) {
    // Imported root assets must never inject files into an excerpt directory.
    if (!ASSET.test(name)) throw new StoryError(`Invalid story file path: ${name}.`);
    const file = files.get(name);
    if (!file) throw new StoryError(`The file ${name} is missing.`);
    assets.set(name, new Uint8Array(await file.arrayBuffer()));
  }

  const kit = unzipSync(tools);
  const build = reader(story, assets, kit);
  build['ayrport-game.json'] = encode(JSON.stringify(manifest(story)));
  for (const [slug, sample] of excerpts) {
    for (const [name, content] of Object.entries(reader(sample, assets, kit)))
      build[`excerpts/${slug}/${name}`] = content;
  }

  // Nothing is compressed. Count repeated assets before allocating a potentially very large ZIP.
  if (
    Object.keys(build).length > 2000 ||
    Object.values(build).reduce((size, file) => size + file.byteLength, 0) > 256 * 1024 * 1024
  )
    throw new StoryError('The version is too large. Reduce the files or the number of excerpts.');
  return new File([zipSync(build, { level: 0 }) as BlobPart], `${story.id}.zip`, {
    type: 'application/zip',
  });
}

const encode = (value: string) => new TextEncoder().encode(value);

function reader(
  story: Story,
  assets: ReadonlyMap<string, Uint8Array>,
  kit: Record<string, Uint8Array>
) {
  const build = readerFiles(story, kit);
  build['story.json'] = encode(JSON.stringify(story));
  for (const path of storyFiles(story)) build[path] = assets.get(path)!;
  return build;
}

/** The files Studio generates from trusted tools, shared by import checks and builds. */
function readerFiles(story: Story, kit: Record<string, Uint8Array>) {
  const build: Record<string, Uint8Array> = {};
  const used = storyFiles(story);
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
      new Set([...used, ...Object.keys(build)])
    )
  );
  return build;
}

const slugId = (value: string): boolean =>
  typeof value === 'string' && value.length <= 64 && /^[a-z0-9]+(-[a-z0-9]+)*$/.test(value);

/** Build independent, linear readers. Never copy the full story then try to redact it. */
function standaloneExcerpts(story: Story): Map<string, Story> {
  const byId = new Map(story.scenes.map((scene) => [scene.id, scene]));
  const samples = new Map<string, Story>();
  const included = new Set<string>();
  if (!story.excerpts?.length) throw new StoryError('Add a free excerpt for this paid story.');
  if (
    story.excerpts.length > 20 ||
    byId.size !== story.scenes.length ||
    !slugId(story.id) ||
    !byId.has(story.start) ||
    (story.direction !== undefined && !['ltr', 'rtl'].includes(story.direction))
  )
    throw new StoryError('Check the story’s scenes and excerpts before saving.');
  for (const { slug, title, scenes: path, durationSeconds, routeId } of story.excerpts) {
    if (
      !slugId(slug) ||
      typeof title !== 'string' ||
      !title.trim() ||
      title.length > 80 ||
      samples.has(slug) ||
      !byId.has(routeId) ||
      !Array.isArray(path) ||
      !path.length ||
      new Set(path).size !== path.length
    )
      throw new StoryError('Give each excerpt a unique slug and a valid path.');
    const scenes = path.map((id, i) => {
      const scene = byId.get(id);
      const next = path[i + 1];
      if (!scene || !slugId(id) || (next && (scene.next !== next || scene.choices)))
        throw new StoryError('Use consecutive scenes without a choice inside the excerpt.');
      included.add(id);
      return publicScene(scene, next);
    });
    if (
      !Number.isInteger(durationSeconds) ||
      durationSeconds < 1 ||
      durationSeconds > 120 ||
      scenes.reduce((sum, scene) => sum + scene.durationSeconds, 0) !== durationSeconds
    )
      throw new StoryError('Check the excerpt’s duration. Use up to 120 whole seconds.');
    // The bridge verifies that routeId exists locally. Continue sends the slug to the full
    // reader, which alone knows the real route. Omit migrations and every other excerpt.
    samples.set(slug, {
      formatVersion: 1,
      id: story.id,
      title: story.title,
      language: story.language,
      direction: story.direction,
      start: path[0],
      scenes,
      excerpts: [{ slug, title, scenes: path, durationSeconds, routeId: path[path.length - 1] }],
    });
  }
  if (included.size === byId.size)
    throw new StoryError('Leave at least one scene outside the free excerpts.');
  return samples;
}

/** No choices, conditional text, extra assets, chapter references or custom reader extensions. */
function publicScene(scene: Scene, next: string | undefined): Scene {
  const {
    id,
    title,
    description,
    durationSeconds,
    text,
    paragraphIds,
    paragraphCueSeconds,
    captions,
    audio,
    image,
    motion,
    interaction,
    hotspots,
  } = scene;
  if (
    (image !== undefined && !/^art\/[a-zA-Z0-9_-]+\.(svg|png|webp|jpg)$/.test(image)) ||
    (audio !== undefined && !/^audio\/[a-zA-Z0-9_-]+\.mp3$/.test(audio))
  )
    throw new StoryError('Use a picture or MP3 file from this story for each excerpt scene.');
  // Version imports can carry arbitrary extensions. Only accept the reader's scalar values.
  if (
    !Number.isFinite(durationSeconds) ||
    durationSeconds <= 0 ||
    ![title, description, ...text, ...(captions ?? [])].every(
      (value) => typeof value === 'string'
    ) ||
    (motion !== undefined && !['none', 'drift', 'rise'].includes(motion)) ||
    (paragraphIds && !paragraphIds.every(slugId)) ||
    (paragraphCueSeconds &&
      (paragraphCueSeconds.length !== text.length ||
        paragraphCueSeconds[0] !== 0 ||
        paragraphCueSeconds.some(
          (cue, i) =>
            !Number.isFinite(cue) || cue >= (paragraphCueSeconds[i + 1] ?? durationSeconds)
        ))) ||
    (interaction &&
      (typeof interaction.label !== 'string' ||
        typeof interaction.reveal !== 'string' ||
        !Number.isFinite(interaction.atSeconds)))
  )
    throw new StoryError('Check the excerpt’s text, timing and interactions.');
  return {
    id,
    title,
    description,
    durationSeconds,
    text,
    paragraphIds,
    paragraphCueSeconds,
    captions,
    audio,
    image,
    motion,
    next,
    interaction: interaction && {
      label: interaction.label,
      reveal: interaction.reveal,
      atSeconds: interaction.atSeconds,
    },
    hotspots: hotspots?.map((point) => {
      const { id, label, text, x, y } = point as Record<string, unknown>;
      if (
        typeof id !== 'string' ||
        !slugId(id) ||
        typeof label !== 'string' ||
        typeof text !== 'string' ||
        ((x !== undefined || y !== undefined) && (!Number.isFinite(x) || !Number.isFinite(y)))
      )
        throw new StoryError('Check the objects in the excerpt.');
      return { id, label, text, x, y };
    }),
  };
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
