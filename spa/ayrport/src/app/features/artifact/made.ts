import { type List, isLinked, listIn, parseList, printList, textIn } from './contents';
import { mediaType } from './media-type';
import { StudioProblem } from './problem';
import { PLAN } from './change';
import {
  type ArtifactProject,
  CONTENTS,
  SOURCE_LIST,
  WEB_BUILD,
  aboutFile,
  buildOf,
  describeFile,
  listFor,
  putFile,
  removeFile,
  textOf,
} from './project';

/** A picture or a recording that the AI model made. It waits with the title for a week, and stays while it is in the draft. */
export interface MadeFile {
  sha256: string;
  type: string;
  bytes: number;
  /** For its name in the work, without a folder. */
  name: string;
  /** What a picture shows. */
  description: string | null;
  /** Of three in different styles: what this one is called. */
  style: string | null;
  /** The picture that it was made from. */
  before: string | null;
}

/** What was asked for, as far as the files of the work are about it. */
export interface MadeFor {
  /** The name of the picture that should change. */
  change?: string | null;
  /** What a recording says. */
  words?: string;
}

/** What `ayr.json` says about how a file was made, in the words of the IPTC (LIST-13). */
export const BY_AI = 'trainedAlgorithmicMedia';
export const PARTLY_BY_AI = 'compositeWithTrainedAlgorithmicMedia';
const MARK = 'digitalSourceType';

/** What was said about a picture before another one took its place. */
export interface Was {
  file: List | null;
  alt: string;
}

const same = (one: string, other: string) => one.toLowerCase() === other.toLowerCase();

/** Where the work has this file, or null. What a build has copied doesn't count. */
export function placeOf(project: ArtifactProject | null, sha256: string | null): string | null {
  const built = new Set(buildOf(project)?.made);
  return (
    project?.files.find(
      (file) => 'sha256' in file && file.sha256 === sha256 && !built.has(file.path)
    )?.path ?? null
  );
}

/** The picture whose place it takes, or null: another kind of file can't have the same name, and a new one has no other. */
export function replaces(project: ArtifactProject | null, made: MadeFile): string | null {
  const path = made.before && placeOf(project, made.before);
  return path && mediaType(path) === made.type ? path : null;
}

/** A name that nothing has yet, where the work or what builds it finds its files. Also that of the words beside it is free. */
function freePlace(project: ArtifactProject, { name, type }: MadeFile): string {
  const build = buildOf(project)?.kind;
  const root = build === WEB_BUILD ? 'source/public/' : build ? 'source/' : '';
  const folder = root + (type.startsWith('image/') ? 'pictures/' : 'voices/');
  const dot = name.lastIndexOf('.');
  const taken = (path: string) => project.files.some((file) => same(file.path, path));
  for (let count = 1; ; count++) {
    const stem = folder + name.slice(0, dot) + (count > 1 ? `-${count}` : '');
    if (!taken(stem + name.slice(dot)) && !taken(stem + '.txt')) return stem + name.slice(dot);
  }
}

/** The picture that the work shows on its page, and what it says about it. */
const coverOf = (project: ArtifactProject): List =>
  listIn(parseList(textOf(project, CONTENTS) ?? ''), 'cover');
function withCoverAlt(project: ArtifactProject, alt: string): ArtifactProject {
  const text = textOf(project, CONTENTS)!;
  const list = parseList(text)!;
  list['cover'] = { ...listIn(list, 'cover'), alt };
  return putFile(project, { path: CONTENTS, text: printList(list, text) });
}

/**
 * The project with a picture or a recording that the AI model made, and the work says so. A changed one takes the place of the one that
 * it was made from, where it is the same kind of file.
 */
export function withMade(
  project: ArtifactProject,
  made: MadeFile,
  { words }: MadeFor = {}
): { project: ArtifactProject; path: string; was: Was | null } {
  const source = placeOf(project, made.before);
  const old = source ? (aboutFile(project, source) ?? null) : null;
  const place = replaces(project, made);
  const path = place ?? freePlace(project, made);
  const cover = coverOf(project);
  const covers = !!place && cover['file'] === place;
  const about: List = {
    description: made.description || undefined,
    // Of what somebody else made, a part is still theirs.
    [MARK]: made.before && textIn(old, MARK) !== BY_AI ? PARTLY_BY_AI : BY_AI,
  };
  if (old && !place) for (const name of ['creators', 'license', 'origin']) about[name] = old[name];
  let next = putFile(project, { path, sha256: made.sha256 });
  if (words) {
    const spoken = path.replace(/\.[^.]+$/, '.txt');
    next = putFile(next, { path: spoken, text: words.trim() + '\n' });
    about['transcript'] = spoken.slice(listFor(path)[1].length);
  }
  next = describeFile(next, path, about);
  return {
    project: covers ? withCoverAlt(next, made.description ?? '') : next,
    path,
    was: place ? { file: old, alt: covers ? textIn(cover, 'alt') : '' } : null,
  };
}

/**
 * The project without it, or with the picture that it had taken the place of.
 * @param was What this browser remembers of that one.
 * @param earlier What the AI model said about that one, if it had made it too.
 */
export function withoutMade(
  project: ArtifactProject,
  made: MadeFile,
  { change, words }: MadeFor = {},
  was: Was | null = null,
  earlier: MadeFile | null = null
): ArtifactProject {
  const path = placeOf(project, made.sha256);
  if (!path) return project;
  const now = aboutFile(project, path) ?? {};
  if (
    made.before &&
    !placeOf(project, made.before) &&
    mediaType(path) === mediaType(change ?? '')
  ) {
    const about: List = was
      ? {
          ...Object.fromEntries(Object.keys(now).map((name) => [name, undefined])),
          ...was.file,
          path: path.slice(listFor(path)[1].length),
        }
      : {
          description: earlier?.description || undefined,
          // Without a word about it, it is theirs alone.
          ...(!earlier && now[MARK] === PARTLY_BY_AI && { [MARK]: undefined }),
        };
    const next = describeFile(putFile(project, { path, sha256: made.before }), path, about);
    return coverOf(project)['file'] === path
      ? withCoverAlt(next, was?.alt || textIn(about, 'description'))
      : next;
  }
  const transcript = textIn(now, 'transcript');
  const spoken = transcript && listFor(path)[1] + transcript;
  const next = removeFile(project, path);
  // Its words go with it, unless somebody has written into them.
  return spoken && words && textOf(next, spoken) === words.trim() + '\n'
    ? removeFile(next, spoken)
    : next;
}

/** As the pages of the work name it. What builds a work copies it to there. */
export const inWork = (path: string): string => path.replace(/^source\/(?:public\/)?/, '');

/** The pages and scripts that name a file. `ayr.json` follows by itself. */
export const namedIn = (project: ArtifactProject | null, path: string): string[] => {
  const built = new Set(buildOf(project)?.made);
  return (project?.files ?? [])
    .filter(
      (file) =>
        'text' in file &&
        file.path !== CONTENTS &&
        file.path !== SOURCE_LIST &&
        file.path !== PLAN &&
        !built.has(file.path) &&
        isLinked(file.text, inWork(path))
    )
    .map((file) => file.path);
};
