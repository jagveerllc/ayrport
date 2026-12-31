import type { ParamMap } from '@angular/router';

/** What its file says that a work is. An action names a button, never an access rule. An unknown one is `explore`. */
export interface PublicArtifact {
  action?: string | null;
  categories?: readonly string[];
}

const actions: Record<string, string> = {
  explore: $localize`Explore`,
  play: $localize`Play`,
  read: $localize`Read`,
  watch: $localize`Watch`,
  listen: $localize`Listen`,
  view: $localize`View`,
};

export const actionLabel = ({ action }: PublicArtifact = {}) =>
  Object.hasOwn(actions, action ?? '') ? actions[action!] : actions['explore'];

export function artifactSlug(raw: string | null): string | null {
  return raw && raw.length <= 64 && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(raw) ? raw : null;
}

const NAMES: Record<string, string> = {
  game: $localize`Game`,
  story: $localize`Story`,
  poem: $localize`Poem`,
  comic: $localize`Comic`,
  picture: $localize`Picture`,
  animation: $localize`Animation`,
  music: $localize`Music`,
  audio: $localize`Audio`,
  film: $localize`Film`,
  lesson: $localize`Lesson`,
  tool: $localize`Tool`,
};

/** The categories of the format. The list always offers them, and a maker may use others too. */
export const CATEGORIES: readonly string[] = Object.keys(NAMES);

export const categoryName = (slug: string) =>
  Object.hasOwn(NAMES, slug)
    ? NAMES[slug]
    : slug.charAt(0).toUpperCase() + slug.slice(1).replaceAll('-', ' ');

/** What a work is, under its name in a list. Without a word of its own about that, it is only the label. */
export const artifactLine = (work: PublicArtifact, label?: string) =>
  [
    ...(work.action ? [actionLabel(work)] : []),
    ...(work.categories ?? []).slice(0, 2).map(categoryName),
    label,
  ]
    .filter(Boolean)
    .join(' · ');

const CHAPTER = /^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$/;
/** The chapter that the address asks for. The server knows whether the work has it. */
export function chapterOf(query: ParamMap): string | null {
  const chapter = query.get('chapter');
  return chapter && CHAPTER.test(chapter) ? chapter : null;
}
