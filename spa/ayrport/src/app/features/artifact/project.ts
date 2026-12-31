import {
  type List,
  fileIn,
  isLinked,
  listIn,
  moveInContents,
  parseList,
  printList,
  withFile,
  withMembers,
} from './contents';
import { StudioProblem } from './problem';

/** A file of a work: its text, or for a picture, a sound and everything else the SHA-256 of what the title keeps. */
export type ArtifactFile = { path: string; text: string } | { path: string; sha256: string };

/** What is written in Studio: an `.ayr` file, unpacked. Every file has the name that it has in the `.ayr` file. */
export interface ArtifactProject {
  files: ArtifactFile[];
}

/** What the work says about itself. */
export const CONTENTS = 'ayr.json';
/** What the work was made from, with a list of its own. */
export const SOURCE = 'source/';
export const SOURCE_LIST = 'source/source.json';
/** The lists that say something about each file, and the folder that the names in them are in. */
export const LISTS = [
  [CONTENTS, ''],
  [SOURCE_LIST, SOURCE],
] as const;
export const listFor = (path: string) => LISTS[path.startsWith(SOURCE) ? 1 : 0];

export const MAX_DRAFT = 2 * 1024 * 1024;
export const MAX_FILE = 64 * 1024 * 1024;
export const MAX_FILES = 1000;
const MAX_PATH = 240;

/** Files that somebody can read and write here. */
export const isTextFile = (path: string): boolean =>
  /\.(?:html?|css|m?js|cjs|json|ts|tsx|jsx|txt|md|svg|vtt|srt|glsl|vert|frag|wgsl|xml|csv|ya?ml|gd|godot|tscn|tres|cfg|import|uid|gdshader(?:inc)?|gdextension|webmanifest)$/i.test(
    path
  ) || /(?:^|\/)(?:\.gdignore|LICENSE|NOTICE|COPYING|README|AUTHORS)$/i.test(path);

export const encode = (text: string) => new TextEncoder().encode(text);

// As PackagePath on the server has them.
const privateName =
  /^(?:\.env(?:\..*)?|\.git|\.ssh|\.npmrc|node_modules|id_rsa|id_ed25519|id_ecdsa|thumbs\.db|__macosx)$|\.(?:pem|key|p12|pfx|kdbx|jks|keystore|sqlite3?|tfstate|(?:js|mjs|css)\.map)$/i;
const credentials =
  /(?:^|[-_.])(?:creds|credentials?|secrets?|service[-_]?account|private[-_]?key|env)(?:$|[-_.])/i;
// ZIP-12 and ZIP-13 of the format.
const forbidden =
  /[\\:*?"<>|#%\p{C}\p{Zl}\p{Zp}\u034f\u17b4\u17b5\u180b-\u180f\ufe00-\ufe0f\u115f\u1160\u2800\u3164\uffa0]|(?! )\p{Zs}/u;
const device = /^(?:con|prn|aux|nul|conin\$|conout\$|(?:com|lpt)[0-9¹²³]) *$/i;

/** Why a work can't have a file of this name, for the person who chose it. */
export function pathIssue(path: string): string {
  const parts = path.split('/');
  const name = parts[parts.length - 1];
  if (!path || parts.some((part) => !part || part === '.' || part === '..'))
    return 'Give the file a name, such as “pictures/cover.webp”.';
  if (path.length > MAX_PATH || encode(path).length > MAX_PATH)
    return 'The name is longer than 240 characters.';
  if (forbidden.test(path) || path.normalize('NFC') !== path)
    return 'The name has a character that doesn’t work everywhere. Use letters, numbers, spaces, dots, hyphens and underscores.';
  if (parts.some((part) => /^ | $|\.$/.test(part) || device.test(part.split('.', 1)[0])))
    return 'Not every computer can have a file with this name.';
  if (
    parts.some((part) => privateName.test(part)) ||
    ((!name.includes('.') || /\.(?:json|txt|ya?ml|ini|env)$/i.test(name)) && credentials.test(name))
  )
    return 'A name like this is for keys, passwords or a tool’s own files. They don’t belong in a work. Rename the file if it is something else.';
  if (/^(?:mimetype|meta-inf|__ayr)$/i.test(parts[0])) return 'The format uses this name itself.';
  return '';
}

export const validPath = (path: string): boolean => !pathIssue(path);

const record = (value: unknown): value is Record<string, unknown> =>
  !!value && typeof value === 'object' && !Array.isArray(value);

/** What the server takes as a draft. */
export function isProject(value: unknown): value is ArtifactProject {
  if (!record(value) || Object.keys(value).join() !== 'files') return false;
  const files = value['files'];
  if (!Array.isArray(files) || files.length > MAX_FILES) return false;
  const paths = new Set<string>();
  const folders = new Set<string>();
  let length = 0;
  for (const file of files) {
    if (!record(file) || Object.keys(file).length !== 2) return false;
    const { path, sha256: hash, text } = file;
    if (typeof path !== 'string' || !validPath(path)) return false;
    const key = path.toLowerCase();
    if (paths.has(key) || folders.has(key)) return false;
    paths.add(key);
    for (let slash = key.indexOf('/'); slash >= 0; slash = key.indexOf('/', slash + 1)) {
      const folder = key.slice(0, slash);
      if (paths.has(folder)) return false;
      folders.add(folder);
    }
    if ('sha256' in file) {
      if (typeof hash !== 'string' || !/^[a-f0-9]{64}$/.test(hash)) return false;
    } else if (
      typeof text !== 'string' ||
      (length += text.length) > MAX_DRAFT ||
      text.includes('\0') ||
      /[\uD800-\uDFFF]/u.test(text)
    )
      return false;
  }
  return encode(JSON.stringify(value)).length <= MAX_DRAFT;
}

export const projectHashes = (project: ArtifactProject): string[] => [
  ...new Set(project.files.flatMap((file) => ('sha256' in file ? [file.sha256] : []))),
];

export const textOf = (project: ArtifactProject | null, path: string): string | null => {
  const file = project?.files.find((one) => one.path === path);
  return file && 'text' in file ? file.text : null;
};

function checked(files: ArtifactFile[]): ArtifactProject {
  const project = { files };
  if (!isProject(project))
    throw new StudioProblem(
      files.length > MAX_FILES
        ? 'A work can have 1,000 files.'
        : 'Two files have the same name, or all texts together are larger than 2 MiB.'
    );
  return project;
}

/** The project with this file, in the place of one with the same name. */
export function putFile(project: ArtifactProject, file: ArtifactFile): ArtifactProject {
  const files = project.files.slice();
  const index = files.findIndex((item) => item.path === file.path);
  if (index < 0) files.push(file);
  else files[index] = file;
  return checked(files);
}

/** What the work says about one of its files. */
export function aboutFile(project: ArtifactProject | null, path: string): List | undefined {
  const [list, folder] = listFor(path);
  return fileIn(parseList(textOf(project, list) ?? ''), path.slice(folder.length));
}

/** The project where the work says this about one of its files, beside what it says already. */
export function describeFile(project: ArtifactProject, path: string, about: List): ArtifactProject {
  const [name, folder] = listFor(path);
  const text = textOf(project, name);
  const list = parseList(text ?? '');
  if (text === null || !list)
    throw new StudioProblem(
      `${name} has a mistake in it, so it can’t say what this is and who made it. Repair it first.`
    );
  const next = withFile(list, path.slice(folder.length), about);
  return putFile(project, { path: name, text: printList(next, text) });
}

/** The picture that the work shows on its page, and what it says about it. */
export const coverOf = (project: ArtifactProject): List =>
  listIn(parseList(textOf(project, CONTENTS) ?? ''), 'cover');

export function withCoverAlt(project: ArtifactProject, alt: string): ArtifactProject {
  const text = textOf(project, CONTENTS)!;
  const list = parseList(text)!;
  list['cover'] = { ...listIn(list, 'cover'), alt };
  return putFile(project, { path: CONTENTS, text: printList(list, text) });
}

/** To compare two files: the text, or the SHA-256. */
export const contentOf = (file: ArtifactFile | undefined): string | undefined =>
  file && ('text' in file ? file.text : file.sha256);

/** What an AI model said about each picture that it drew, by the SHA-256 of the picture. */
export type Drawn = ReadonlyMap<string, { made: { description: string | null } }>;

/**
 * The project with files that somebody brings, each in the place of one with the same name. Another file than the one that was there isn't
 * what an AI model made, and doesn't show what the model said about that one.
 */
export function bringFiles(
  project: ArtifactProject,
  files: readonly ArtifactFile[],
  drawn: Drawn = new Map()
): ArtifactProject {
  const brought = new Map(files.map((file) => [file.path, file]));
  return project.files.reduce(
    (now, old) => {
      const { path } = old;
      if (!brought.has(path) || contentOf(brought.get(path)) === contentOf(old)) return now;
      const said = ('sha256' in old && drawn.get(old.sha256)?.made.description) || null;
      const { digitalSourceType: made, description } = aboutFile(now, path) ?? {};
      // A list that comes along can say something new about it.
      if (made !== aboutFile(project, path)?.['digitalSourceType']) return now;
      const next =
        made || (said && description === said)
          ? describeFile(now, path, {
              digitalSourceType: undefined,
              ...(description === said && { description: undefined }),
            })
          : now;
      const { file, alt } = coverOf(next);
      return said && file === path && alt === said ? withCoverAlt(next, '') : next;
    },
    files.reduce(putFile, project)
  );
}

/**
 * Renames a file, also where `ayr.json` and the list of the source name it. What one of them says about it goes along into the other. A page
 * or a script that names it stays as it is.
 */
export function renameFile(project: ArtifactProject, from: string, to: string): ArtifactProject {
  if (!project.files.some((file) => file.path === from))
    throw new StudioProblem('This file isn’t there.');
  const renamed = checked(
    relink(
      project.files.map((file) => (file.path === from ? { ...file, path: to } : file)),
      from,
      to
    )
  );
  const [list] = listFor(to);
  const { file, alt } = coverOf(project);
  const said: List = {
    ...(file === from && { description: alt }),
    ...aboutFile(project, from),
  };
  if (list === listFor(from)[0] || !Object.keys(said).length) return renamed;
  // Each list names only the files on its own side.
  const about: List = { ...said, transcript: undefined };
  delete about['path'];
  if (listIn(said, 'license')['file'])
    about['license'] = withMembers(listIn(said, 'license'), { file: undefined });
  const listed =
    list === SOURCE_LIST && textOf(renamed, list) === null
      ? putFile(renamed, { path: list, text: printList({ kind: 'web' }) })
      : renamed;
  return describeFile(listed, to, about);
}

export function removeFile(project: ArtifactProject, path: string): ArtifactProject {
  return checked(
    relink(
      project.files.filter((file) => file.path !== path),
      path,
      null
    )
  );
}

function relink(files: ArtifactFile[], from: string, to: string | null): ArtifactFile[] {
  return files.map((file) => {
    if (!('text' in file) || (file.path !== CONTENTS && file.path !== SOURCE_LIST)) return file;
    const folder = file.path === SOURCE_LIST ? SOURCE : '';
    const inside = (path: string | null) =>
      path?.startsWith(folder) ? path.slice(folder.length) : null;
    const before = inside(from);
    // The work doesn't name what is in its source.
    const after = !folder && to?.startsWith(SOURCE) ? null : inside(to);
    if (before === null || !isLinked(file.text, before)) return file;
    const list = parseList(file.text);
    return list
      ? { path: file.path, text: printList(moveInContents(list, before, after), file.text) }
      : file;
  });
}

/** How a project gets from its source to what plays, or null when its files are what plays. */
export function buildOf(project: ArtifactProject | null): Build | null {
  const list = parseList(textOf(project, SOURCE_LIST) ?? '');
  const kind = list?.['kind'];
  if (!list || (kind !== 'godot' && kind !== WEB_BUILD)) return null;
  const last = list[BUILD];
  const made =
    record(last) && Array.isArray(last['files'])
      ? last['files'].filter((path) => typeof path === 'string')
      : [];
  return {
    kind,
    made,
    from: record(last) && typeof last['from'] === 'string' ? last['from'] : null,
  };
}

export interface Build {
  kind: 'godot' | typeof WEB_BUILD;
  /** The files of the work that the last build made. */
  made: readonly string[];
  /** What the source was then. Null: it hasn't been built. */
  from: string | null;
}

export const WEB_BUILD = 'ayrport.org:vite';
/** Studio's own member in the list of the source: what the last build made, and from what. */
export const BUILD = 'ayrport.org:build';

/** The files that a build reads, as one text to compare. */
export function buildInput(project: ArtifactProject): string {
  const made = new Set(buildOf(project)?.made);
  return JSON.stringify(
    project.files
      .filter(({ path }) => path !== SOURCE_LIST && path !== CONTENTS && !made.has(path))
      .map((file) => [file.path, 'text' in file ? file.text : file.sha256])
      .sort(([a], [b]) => (a < b ? -1 : 1))
  );
}

/** What a player loads, as one text to compare. Words about the work and its source change nothing that plays. */
export function playedFiles(project: ArtifactProject): string {
  const list = parseList(textOf(project, CONTENTS) ?? '');
  return JSON.stringify([
    list && [list['entry'], list['uses'], list['requires'], list['boards'], list['achievements']],
    project.files
      .filter(({ path }) => path !== CONTENTS && !path.startsWith(SOURCE))
      .map((file) => [file.path, 'text' in file ? file.text : file.sha256]),
  ]);
}

/** The files that two projects don't have alike. */
export function changedFiles(local: ArtifactProject, other: unknown): string[] {
  const byPath = (project: ArtifactProject) =>
    new Map(
      project.files.map((file) => [file.path, 'text' in file ? 'text:' + file.text : file.sha256])
    );
  const left = byPath(local);
  const right = isProject(other) ? byPath(other) : new Map<string, string>();
  return [...new Set([...left.keys(), ...right.keys()])]
    .filter((path) => left.get(path) !== right.get(path))
    .sort();
}
