import type { Narration, Take } from './narration';

/** The Story tools' authoring format, version 1. `sdk/stories/story.schema.json` says what each part means. */
export interface Choice {
  id: string;
  label: string;
  next: string;
}

export interface Excerpt {
  slug: string;
  title: string;
  scenes: string[];
  durationSeconds: number;
  routeId: string;
  suitability?: 'general' | 'mature';
  contentNotes?: string;
}

export interface Scene {
  id: string;
  title: string;
  description: string;
  text: string[];
  durationSeconds: number;
  chapterId?: string;
  image?: string;
  motion?: 'none' | 'drift' | 'rise';
  audio?: string;
  captions?: string[];
  next?: string;
  choices?: Choice[];
  paragraphIds?: string[];
  paragraphCueSeconds?: number[];
  variants?: { whenChoiceId: string; text: string[] }[];
  hotspots?: unknown[];
  interaction?: { label: string; reveal: string; atSeconds: number };
}

export interface Story {
  formatVersion: 1;
  format?: string;
  id: string;
  title: string;
  language: string;
  direction?: 'ltr' | 'rtl';
  start: string;
  migrations?: Record<string, string>;
  assets?: string[];
  scenes: Scene[];
  excerpts?: Excerpt[];
}

/** What follows a scene in the editor, when it isn't a certain scene: the next one in the list, or nothing. */
export const FOLLOWING = '';
export const END = '-';

/** A scene as its form shows it. The last one in the list never has `FOLLOWING`. */
export interface EditedScene extends Omit<Scene, 'text' | 'captions' | 'next' | 'choices'> {
  /** Draft-only. Recordings, personal consent details and provider evidence never ship. */
  narration?: Narration;
  /** Private library versions behind the rendered scene picture. */
  artSources?: string[];
  /** Draft-only. Paragraph time and alternative text need the author's review. */
  reviewParagraphs?: boolean;
  /** Paragraphs, with an empty line between them. */
  text: string;
  /** One sound per line. */
  captions: string;
  next: string;
  /** Empty unless the reader decides. */
  choices: Choice[];
}

export interface EditedExcerpt extends Omit<Excerpt, 'scenes' | 'durationSeconds'> {
  /** Obsolete path-only approvals in old drafts are ignored and stripped on export. */
  approved?: string[];
  first: string;
  last: string;
}

export interface EditedStory extends Omit<Story, 'start' | 'scenes' | 'excerpts'> {
  scenes: EditedScene[];
  excerpts: EditedExcerpt[];
}

export interface Problem {
  text: string;
  /** This check can only be completed once the rewritten scene is in the editor. */
  requiresParagraphReview?: true;
  /** The scene to change. */
  scene?: string;
}

/** The parts of a scene that only the Story tools write. The editor keeps them. */
export const TOOL_PARTS = {
  variants: 'text that depends on an earlier choice',
  hotspots: 'objects to look at',
  interaction: 'a passage to reveal',
  paragraphCueSeconds: 'a time for each paragraph',
} as const;

/** Something the writer can put right. Its message is for them. */
export class StoryError extends Error {}

const MAX_PARAGRAPH = 4000;
const MAX_EXCERPT_SECONDS = 120;

/** New scenes, choices and excerpts keep their id for good: readers' bookmarks name them. */
export function newId(prefix: string): string {
  const bytes = crypto.getRandomValues(new Uint8Array(4));
  return `${prefix}-${Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('')}`;
}

export function newScene(next: string): EditedScene {
  return {
    id: newId('scene'),
    title: '',
    description: '',
    text: '',
    captions: '',
    durationSeconds: readingSeconds(''),
    next,
    choices: [],
  };
}

const split = (text: string, by: RegExp): string[] =>
  text
    .split(by)
    .map((part) => part.trim())
    .filter(Boolean);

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
  return split(scene.text, /\n\s*\n/).map((text, i) => ({
    text,
    id: scene.paragraphIds?.[i] ?? 'p-' + (i + 1),
  }));
}

/** A bookmark can survive a rewrite. A generated reading is approved only for its exact text. */
export function voiceProblem(scene: EditedScene, lines = transcript(scene)): string | undefined {
  const stale = scene.narration?.takes.find(
    (take) =>
      take.evidence?.operation === 'voice' &&
      !lines.some((line) => line.id === take.paragraph && line.text === take.transcript)
  );
  if (stale) return 'Replace or remove the generated reading that no longer matches its paragraph.';
  return undefined;
}

/** Exact matches carry their bookmark across a move. For a split, keep the old ID on
 * the first fragment. Never assign an unrelated paragraph a former bookmark by position. */
export function revisedScene(scene: EditedScene, text: string): EditedScene {
  const before = split(scene.text, /\n\s*\n/);
  const after = split(text, /\n\s*\n/);
  const ids = before.map((_, i) => scene.paragraphIds?.[i] ?? 'p-' + (i + 1));
  const used = new Set<number>();
  const matches = after.map((line) => {
    const at = before.findIndex((old, i) => old === line && !used.has(i));
    if (at >= 0) used.add(at);
    return at;
  });
  // A single edit in place keeps its bookmark. A split may retain its first
  // fragment's ID, but a deleted paragraph's ID must not fill a different gap.
  const oneEdit = before.length === after.length && before.length - used.size === 1;
  const paragraphIds = matches.map((at, index) => {
    if (at >= 0) return ids[at];
    if (oneEdit && !used.has(index)) return ids[index];
    const source = before.findIndex(
      (old, i) =>
        !used.has(i) &&
        old.startsWith(after[index]) &&
        after[index + 1] &&
        old
          .slice(after[index].length)
          .trimStart()
          .startsWith(after[index + 1])
    );
    if (source < 0) return newId('p');
    used.add(source);
    return ids[source];
  });
  const review =
    (scene.paragraphCueSeconds || scene.variants || scene.audio || scene.narration) &&
    JSON.stringify(before) !== JSON.stringify(after);
  // A mix has a fixed playback order. Keep the individual takes for a new mix.
  const mixChange =
    review &&
    scene.narration?.mixedSeconds &&
    scene.narration.takes.some((take) => take.evidence?.operation === 'voice')
      ? editTakes(scene, scene.narration.takes)
      : {};
  const followsText =
    !scene.audio &&
    !scene.paragraphCueSeconds &&
    scene.durationSeconds === readingSeconds(scene.text);
  return {
    ...scene,
    text,
    paragraphIds,
    ...(review ? { reviewParagraphs: true } : {}),
    ...mixChange,
    ...(followsText ? { durationSeconds: readingSeconds(text) } : {}),
  };
}

/** How long autoplay shows a scene with this text: three words a second, and time for the picture. */
export function readingSeconds(text: string): number {
  let words = 0;
  for (const part of new Intl.Segmenter(undefined, { granularity: 'word' }).segment(text))
    if (part.isWordLike) words++;
  return Math.ceil(words / 3) + 4;
}

export function edit(story: Story): EditedStory {
  const { start, scenes, excerpts = [], ...kept } = story;
  if (!scenes.some((scene) => scene.id === start))
    throw new StoryError('The starting scene is missing.');
  // Move the starting scene to the front, keeping all explicit links intact.
  const ordered = [
    ...scenes.filter((scene) => scene.id === start),
    ...scenes.filter((scene) => scene.id !== start),
  ];
  return {
    ...kept,
    scenes: ordered.map(({ next, choices = [], captions = [], ...scene }, i) => ({
      ...scene,
      text: scene.text.join('\n\n'),
      captions: captions.join('\n'),
      choices,
      next: !next ? END : next === ordered[i + 1]?.id ? FOLLOWING : next,
    })),
    excerpts: excerpts.map(({ scenes: path, durationSeconds: _, ...excerpt }) => ({
      ...excerpt,
      first: path[0],
      last: path[path.length - 1],
    })),
  };
}

/** Approvals live only in this editing session. Never trust a flag in an imported
 * package or a shared draft. A Blob is immutable, so an in-place path replacement
 * also requires another review, even if the name and size remain identical. */
interface Approval {
  content: string;
  media: Blob[];
}

const approvals = new WeakMap<EditedExcerpt, Approval>();

function publicParts(
  excerpt: EditedExcerpt,
  ids: string[],
  story: EditedStory,
  files: ReadonlyMap<string, Blob> | ReadonlySet<string>
): Approval | null {
  if (!ids.length) return null;
  const byId = new Map(story.scenes.map((scene) => [scene.id, scene]));
  const media: Blob[] = [];
  const scenes: EditedScene[] = [];
  for (const id of ids) {
    const scene = byId.get(id);
    if (!scene) return null;
    scenes.push(scene);
    for (const path of [scene.image, scene.audio]) {
      if (!path) continue;
      const file = 'get' in files && files.get(path);
      if (!file) return null;
      media.push(file);
    }
  }
  return {
    content: JSON.stringify([
      story.id,
      story.title,
      story.language,
      story.direction,
      excerpt,
      scenes,
    ]),
    media,
  };
}

export function approveExcerpt(
  excerpt: EditedExcerpt,
  ids: string[],
  story: EditedStory,
  files: ReadonlyMap<string, Blob>
): EditedExcerpt {
  const reviewed = { ...excerpt };
  const parts = publicParts(reviewed, ids, story, files);
  if (parts) approvals.set(reviewed, parts);
  return reviewed;
}

export function approvedPath(
  excerpt: EditedExcerpt,
  ids: string[],
  story: EditedStory,
  files: ReadonlyMap<string, Blob> | ReadonlySet<string>
): boolean {
  const prior = approvals.get(excerpt);
  if (!prior) return false;
  const current = publicParts(excerpt, ids, story, files);
  return (
    !!current &&
    current.content === prior.content &&
    current.media.length === prior.media.length &&
    current.media.every((file, i) => file === prior.media[i])
  );
}

/** The story as its `story.json` has it. Only one without `problems` can be read. */
export function write(edited: EditedStory): Story {
  const { scenes: list, excerpts, migrations, ...kept } = edited;
  const scenes = list.map(
    (
      {
        next,
        choices,
        captions,
        paragraphIds,
        reviewParagraphs: _,
        narration: _private,
        artSources: _sources,
        ...scene
      },
      i
    ): Scene => {
      const text = split(scene.text, /\n\s*\n/);
      const sounds = split(captions, /\n/);
      const following = next === FOLLOWING ? list[i + 1]?.id : next === END ? undefined : next;
      return {
        ...scene,
        title: scene.title.trim(),
        // Without a picture there is nothing to describe, but the format asks for it.
        description: scene.description.trim() || (scene.image ? '' : scene.title.trim()),
        text,
        // With these the reader pages through a long text and returns to the right paragraph.
        paragraphIds:
          paragraphIds?.length === text.length ? paragraphIds : text.map((_, n) => `p-${n + 1}`),
        ...(sounds.length ? { captions: sounds } : {}),
        ...(choices.length
          ? { choices: choices.map((choice) => ({ ...choice, label: choice.label.trim() })) }
          : following
            ? { next: following }
            : {}),
      };
    }
  );
  const byId = new Map(scenes.map((scene) => [scene.id, scene]));
  const moved = Object.entries(migrations ?? {}).filter(
    ([old, target]) => !byId.has(old) && byId.has(target)
  );
  return {
    ...kept,
    title: kept.title.trim(),
    ...(moved.length ? { migrations: Object.fromEntries(moved) } : {}),
    start: scenes[0].id,
    scenes,
    ...(excerpts.length
      ? {
          excerpts: excerpts.map(({ first, last, approved: _, ...excerpt }) => {
            const path = direct(byId, first, last);
            const end = byId.get(last);
            return {
              ...excerpt,
              title: excerpt.title.trim(),
              scenes: path.map((scene) => scene.id),
              durationSeconds: path.reduce((sum, scene) => sum + scene.durationSeconds, 0),
              routeId: byId.has(excerpt.routeId) ? excerpt.routeId : (end?.next ?? last),
            };
          }),
        }
      : {}),
  };
}

/** The scenes from one to another that follow each other without a choice. Empty when there is no such way. */
function direct(scenes: ReadonlyMap<string, Scene>, first: string, last: string): Scene[] {
  const path: Scene[] = [];
  let scene = scenes.get(first);
  while (scene && !path.includes(scene)) {
    path.push(scene);
    if (scene.id === last) return path;
    scene = scene.next === undefined ? undefined : scenes.get(scene.next);
  }
  return [];
}

const leadsTo = (scene: Scene): string[] =>
  scene.next ? [scene.next] : (scene.choices ?? []).map((choice) => choice.next);

/**
 * What to change before the story can be read. The rules are `validate()` in `sdk/stories/story.py`;
 * `test/fixtures/story-package.json` has the cases both must agree on.
 */
export function problems(
  edited: EditedStory,
  files: ReadonlySet<string> | ReadonlyMap<string, Blob>,
  paid = false
): Problem[] {
  if (!edited.scenes.length || edited.scenes.length > 1000)
    return [{ text: 'Use between one and 1,000 scenes.' }];
  const story = write(edited);
  const scenes = new Map(story.scenes.map((scene) => [scene.id, scene]));
  if (scenes.size !== story.scenes.length || !scenes.has(story.start))
    return [{ text: 'Check the starting scene and duplicate scene IDs.' }];
  const name = (id: string): string => {
    const at = story.scenes.findIndex((scene) => scene.id === id);
    return story.scenes[at]?.title ? `“${story.scenes[at].title}”` : `Scene ${at + 1}`;
  };
  const found: Problem[] = [];
  const order = readingOrder(story.scenes);
  const met = choicesMet(scenes, order);

  if (!story.title || story.title.length > 100)
    found.push({ text: 'Give the story a title of up to 100 characters.' });
  for (const asset of story.assets ?? [])
    if (!files.has(asset)) found.push({ text: `The file ${asset} is missing.` });

  for (const scene of edited.scenes) {
    const record = scene.narration;
    const mismatch = record && voiceProblem(scene);
    if (mismatch)
      found.push({
        scene: scene.id,
        text: name(scene.id) + ' — ' + mismatch,
        requiresParagraphReview: true,
      });
    const missingTake = record?.takes.some((t) => !files.has(t.path));
    if (record && (!record.mixedSeconds || !scene.audio || missingTake))
      found.push({
        scene: scene.id,
        text: name(scene.id) + ' needs a reviewed mix of its narration takes.',
        // A rewrite can be applied to the draft before remixing, but never lose source files.
        requiresParagraphReview:
          scene.reviewParagraphs &&
          !missingTake &&
          record.takes.some((take) => take.evidence?.operation === 'voice')
            ? true
            : undefined,
      });
    if (
      record?.mixedSeconds &&
      (record.mixedSeconds > scene.durationSeconds ||
        scene.paragraphCueSeconds?.some((cue) => cue >= record.mixedSeconds!))
    )
      found.push({
        scene: scene.id,
        text: name(scene.id) + ' needs cues and a screen time that fit the recorded sound.',
      });
    if (
      scene.reviewParagraphs &&
      (scene.variants || scene.paragraphCueSeconds || scene.audio || scene.narration)
    )
      found.push({
        scene: scene.id,
        requiresParagraphReview: true,
        text:
          name(scene.id) + ' needs a review of paragraph times and alternative text after editing.',
      });
  }
  const choiceIds = new Set<string>();
  for (const scene of story.scenes) {
    const add = (text: string) =>
      found.push({ scene: scene.id, text: `${name(scene.id)}: ${text}` });
    if (!scene.title) add('give it a title.');
    else if (scene.title.length > 100 || /[\n\r]/.test(scene.title))
      add('use a title of up to 100 characters on one line.');
    if (
      scene.description.length > MAX_PARAGRAPH ||
      (scene.captions?.length ?? 0) > 50 ||
      scene.captions?.some((line) => line.length > MAX_PARAGRAPH)
    )
      add('check the picture description and sound captions.');
    if (scene.paragraphIds && new Set(scene.paragraphIds).size !== scene.text.length)
      add('give each paragraph a unique ID.');
    if (!scene.text.length) add('write its text.');
    else if (scene.text.length > 50 || scene.text.some((line) => line.length > MAX_PARAGRAPH))
      add('use up to 50 paragraphs of up to 4,000 characters.');
    if (scene.image && !scene.description)
      add('describe the picture for readers who can’t see it.');
    if (!(scene.durationSeconds > 0 && scene.durationSeconds <= 3600))
      add('let it last between 1 and 3,600 seconds.');
    for (const file of [scene.image, scene.audio])
      if (file && !files.has(file)) add(`the file ${file} is missing.`);
    if (scene.choices && (scene.choices.length < 2 || scene.choices.length > 8))
      add('offer between two and eight choices.');
    for (const choice of scene.choices ?? []) {
      if (choiceIds.has(choice.id)) add('give each choice a unique ID.');
      choiceIds.add(choice.id);
      if (choice.label.length > 100 || /[\r\n]/.test(choice.label))
        add('keep choices to one line of up to 100 characters.');
      if (!choice.label) add('say what each choice is.');
      if (!scenes.has(choice.next))
        add(`choose where ${choice.label ? `“${choice.label}”` : 'each choice'} leads.`);
    }
    if (scene.next && !scenes.has(scene.next)) add('choose what comes after it.');
    if (met.has(scene.id) && !partsFit(scene, met.get(scene.id)!))
      add(
        'its parts from the Story tools no longer match its text or its length. Change it back, or ' +
          'remove those parts.'
      );
  }

  const reached = new Set([story.start]);
  for (const id of reached)
    for (const target of leadsTo(scenes.get(id)!)) if (scenes.has(target)) reached.add(target);
  for (const scene of story.scenes.slice(1))
    if (!reached.has(scene.id))
      found.push({
        scene: scene.id,
        text: `${name(scene.id)}: nobody can reach it. Let another scene or a choice lead to it, or delete it.`,
      });
  const circle = findCircle(story.scenes, new Set(order));
  if (circle.length)
    found.push({
      scene: circle[0],
      text: `${circle.map(name).join(' → ')} → ${name(circle[0])}: a story only moves forward. Let one of these lead somewhere else.`,
    });

  if (paid && !story.excerpts?.length)
    found.push({ text: 'Add and approve a free excerpt before saving a paid story.' });
  if (paid && new Set(story.excerpts?.flatMap((part) => part.scenes)).size >= story.scenes.length)
    found.push({ text: 'Leave at least one scene outside your free excerpts for buyers.' });
  for (const [index, excerpt] of (story.excerpts ?? []).entries()) {
    const add = (text: string) =>
      found.push({ text: `Excerpt ${excerpt.title ? `“${excerpt.title}”` : ''}: ${text}` });
    if (paid && !approvedPath(edited.excerpts[index], excerpt.scenes, edited, files))
      add('review and approve its scenes for free readers.');
    if (!excerpt.title || excerpt.title.length > 80) add('give it a title of up to 80 characters.');
    if (!excerpt.scenes.length) add('its scenes have to follow each other without a choice.');
    else if (
      !Number.isInteger(excerpt.durationSeconds) ||
      excerpt.durationSeconds > MAX_EXCERPT_SECONDS
    )
      add(
        `its scenes last ${Math.round(excerpt.durationSeconds * 10) / 10} seconds together. ` +
          `Use whole seconds, up to ${MAX_EXCERPT_SECONDS}.`
      );
  }
  return found;
}

/** Every scene after all that lead to it. Scenes in a circle, and those behind one, are left out. */
function readingOrder(scenes: Scene[]): string[] {
  const waiting = new Map(scenes.map((scene) => [scene.id, 0]));
  for (const target of scenes.flatMap(leadsTo))
    if (waiting.has(target)) waiting.set(target, waiting.get(target)! + 1);
  const byId = new Map(scenes.map((scene) => [scene.id, scene]));
  const order = scenes.filter((scene) => !waiting.get(scene.id)).map((scene) => scene.id);
  for (const id of order)
    for (const target of leadsTo(byId.get(id)!)) {
      const left = (waiting.get(target) ?? 0) - 1;
      waiting.set(target, left);
      if (left === 0) order.push(target);
    }
  return order;
}

/** The scenes of one circle, in reading order: from a scene left out, back until one comes up twice. */
function findCircle(scenes: Scene[], ordered: ReadonlySet<string>): string[] {
  const left = scenes.filter((scene) => !ordered.has(scene.id));
  const path: string[] = [];
  let id = left[0]?.id;
  while (id && !path.includes(id)) {
    path.unshift(id);
    id = left.find((scene) => leadsTo(scene).includes(path[0]))!.id;
  }
  const circle = id ? path.slice(0, path.indexOf(id) + 1) : [];
  const first = circle.indexOf(left.find((scene) => circle.includes(scene.id))?.id ?? '');
  return [...circle.slice(first), ...circle.slice(0, first)];
}

/** The choices a reader may have made by the time they come to each scene. */
function choicesMet(
  scenes: ReadonlyMap<string, Scene>,
  order: string[]
): ReadonlyMap<string, ReadonlySet<string>> {
  const met = new Map(order.map((id) => [id, new Set<string>()]));
  for (const id of order) {
    const scene = scenes.get(id)!;
    const pass = (target: string, choice?: string) => {
      for (const made of met.get(id)!) met.get(target)?.add(made);
      if (choice) met.get(target)?.add(choice);
    };
    if (scene.next) pass(scene.next);
    for (const choice of scene.choices ?? []) pass(choice.next, choice.id);
  }
  return met;
}

function partsFit(scene: Scene, met: ReadonlySet<string>): boolean {
  const { variants = [], interaction, paragraphCueSeconds: cues, text, durationSeconds } = scene;
  return (
    variants.every(
      (variant, i) =>
        variant.text.length === text.length &&
        met.has(variant.whenChoiceId) &&
        variants.findIndex((other) => other.whenChoiceId === variant.whenChoiceId) === i
    ) &&
    (!interaction || interaction.atSeconds < durationSeconds) &&
    (!cues ||
      (cues.length === text.length &&
        cues[0] === 0 &&
        cues.every((cue, i) => cue < (cues[i + 1] ?? durationSeconds))))
  );
}

/** Whether a build's `story.json` is one this editor can open. */
export function isStory(value: unknown): value is Story {
  const story = value as Partial<Story> | null;
  const texts = (item: unknown, ...keys: string[]): boolean =>
    !!item && keys.every((key) => typeof (item as Record<string, unknown>)[key] === 'string');
  return (
    story?.formatVersion === 1 &&
    texts(story, 'id', 'title', 'language', 'start') &&
    Array.isArray(story.scenes) &&
    story.scenes.length > 0 &&
    story.scenes.every(
      (scene) =>
        texts(scene, 'id', 'title', 'description') &&
        !('narration' in scene) &&
        !('artSources' in scene) &&
        Array.isArray(scene.text) &&
        (scene.choices === undefined ||
          (Array.isArray(scene.choices) &&
            scene.choices.every((choice) => texts(choice, 'id', 'label', 'next'))))
    ) &&
    story.scenes.some((scene) => scene.id === story.start) &&
    new Set(story.scenes.map((scene) => scene.id)).size === story.scenes.length &&
    (story.excerpts === undefined ||
      (Array.isArray(story.excerpts) &&
        story.excerpts.every(
          (excerpt) => texts(excerpt, 'slug', 'title', 'routeId') && excerpt.scenes?.length > 0
        )))
  );
}

/** A story as `edit` makes it, which may still miss a lot. */
export function isEdited(value: unknown): value is EditedStory {
  const story = value as Partial<EditedStory> | null;
  const texts = (item: object, ...keys: string[]): boolean =>
    keys.every((key) => typeof (item as Record<string, unknown>)[key] === 'string');
  return (
    story?.formatVersion === 1 &&
    texts(story, 'id', 'title', 'language') &&
    Array.isArray(story.excerpts) &&
    Array.isArray(story.scenes) &&
    story.scenes.length > 0 &&
    story.scenes.every(
      (scene) =>
        texts(scene, 'id', 'title', 'description', 'text', 'captions', 'next') &&
        Array.isArray(scene.choices) &&
        (scene.artSources === undefined ||
          (typeof scene.image === 'string' &&
            Array.isArray(scene.artSources) &&
            scene.artSources.length <= 256 &&
            scene.artSources.every((id) => typeof id === 'string'))) &&
        (scene.narration === undefined ||
          (Array.isArray(scene.narration?.takes) &&
            scene.narration.takes.length <= 100 &&
            scene.narration.takes.every(
              (t) =>
                t &&
                texts(t, 'path', 'name', 'credit', 'consentAt', 'transcript') &&
                /^takes\/[0-9a-f-]+\.bin$/.test(t.path) &&
                (!t.effect || texts(t.effect, 'caption'))
            )))
    )
  );
}

/** The pictures and sounds that a story uses, by their path in the package. */
export const storyFiles = (story: {
  assets?: string[];
  scenes: { image?: string; audio?: string }[];
}): Set<string> =>
  new Set([
    ...(story.assets ?? []),
    ...story.scenes.flatMap(({ image, audio }) => [image, audio].filter((path) => !!path)),
  ] as string[]);

/** The private draft also retains source recordings between versions. */
export function draftFiles(story: EditedStory): Set<string> {
  const files = storyFiles(story);
  for (const scene of story.scenes)
    for (const take of scene.narration?.takes ?? []) files.add(take.path);
  return files;
}

/** Puts a scene after another one, in the way the reader already takes from it. */
export function insertAfter(
  scenes: EditedScene[],
  id: string
): { scenes: EditedScene[]; id: string } {
  const at = scenes.findIndex((scene) => scene.id === id);
  const before = scenes[at];
  const added = newScene(
    !before.choices.length ? before.next : at === scenes.length - 1 ? END : FOLLOWING
  );
  return {
    id: added.id,
    scenes: [
      ...scenes.slice(0, at),
      before.choices.length ? before : { ...before, next: FOLLOWING },
      added,
      ...scenes.slice(at + 1),
    ],
  };
}

/** Takes a scene out. What led to it leads to what came after it; a choice has to be given a new one. */
export function remove(scenes: EditedScene[], id: string): EditedScene[] {
  const at = scenes.findIndex((scene) => scene.id === id);
  const gone = scenes[at];
  const after = gone.next === FOLLOWING ? scenes[at + 1].id : gone.next;
  return lastEnds(
    scenes
      .map((scene, i) => ({
        ...scene,
        next:
          scene.next === id || (i === at - 1 && scene.next === FOLLOWING && gone.next !== FOLLOWING)
            ? after
            : scene.next,
        choices: scene.choices.map((choice) =>
          choice.next === id ? { ...choice, next: '' } : choice
        ),
      }))
      .filter((scene) => scene.id !== id)
  );
}

/** Swaps a scene with its neighbour. In a plain sequence the reading order changes with the list. */
export function move(scenes: EditedScene[], id: string, by: -1 | 1): EditedScene[] {
  const at = scenes.findIndex((scene) => scene.id === id);
  const upper = Math.min(at, at + by);
  const [a, b] = [scenes[upper], scenes[upper + 1]];
  if (!a || !b) return scenes;
  const plain = [a, b].every(
    (scene) => !scene.choices.length && (scene.next === FOLLOWING || scene.next === END)
  );
  const moved = plain
    ? [
        { ...b, next: a.next },
        { ...a, next: b.next },
      ]
    : [b, a];
  return lastEnds([...scenes.slice(0, upper), ...moved, ...scenes.slice(upper + 2)]);
}

const lastEnds = (scenes: EditedScene[]): EditedScene[] =>
  scenes.map((scene, i) =>
    i === scenes.length - 1 && scene.next === FOLLOWING ? { ...scene, next: END } : scene
  );
