import {
  Refused,
  checkDraft,
  isLeftOver,
  open,
  pack,
  withoutDetails,
  type Draft,
  type DraftFile,
  type Problem,
} from '@jagveerllc/ayrport-file';
import {
  fileIn,
  inHtml,
  type List,
  listIn,
  listsIn,
  markIn,
  newContents,
  parseList,
  printList,
  textIn,
  textsIn,
  withFile,
  withMarks,
} from './contents';
import { BY_AI, PARTLY_BY_AI, inWork } from './made';
import {
  BUILD,
  CONTENTS,
  MAX_DRAFT,
  MAX_FILE,
  MAX_FILES,
  SOURCE,
  SOURCE_LIST,
  WEB_BUILD,
  buildOf,
  contentOf,
  encode,
  isProject,
  isTextFile,
  pathIssue,
  putFile,
  removeFile,
  textOf,
  type ArtifactFile,
  type ArtifactProject,
} from './project';
import { StudioProblem } from './problem';

// Between a project and an `.ayr` file or a folder, with the format's own packer. It runs in packing.worker.ts, because reading and
// packing a game can take seconds. The files are somebody's: they are only read here, never opened or run.

/** A file outside of a project: its name in the work, or in a folder that somebody chose. */
export interface NamedFile {
  name: string;
  content: Blob | string;
}

export interface Opened {
  project: ArtifactProject;
  /** What the project names by its SHA-256. */
  attachments: Map<string, Blob>;
  /** Files of a folder that aren't for a work, or signatures of a file. */
  leftOut: string[];
}

export type Checked = Pick<Draft, 'ok' | 'problems' | 'fingerprint' | 'sourceFiles' | 'leftOut'>;
export type PackedFile = Checked & { file: Blob | null };

export interface Packing {
  withoutSource?: boolean;
  allow?: readonly string[];
}

/** Room in the draft for what somebody writes after opening a file. */
const ROOM = 128 * 1024;

const mib = (bytes: number) => `${Math.ceil(bytes / 1024 / 1024).toLocaleString('en')} MiB`;
const hex = (bytes: ArrayBuffer) =>
  Array.from(new Uint8Array(bytes), (byte) => byte.toString(16).padStart(2, '0')).join('');
const sizeIn = (file: ArtifactFile) => encode(JSON.stringify(file)).length + 1;

/** A file as a project has it. Text is only text when it comes back as the same bytes. */
async function collect(
  names: readonly string[],
  read: (name: string) => Promise<Uint8Array>
): Promise<Omit<Opened, 'leftOut'>> {
  if (names.length > MAX_FILES)
    throw new StudioProblem(
      `There are ${names.length.toLocaleString('en')} files. A work in Studio can have 1,000. Upload the finished file as a version instead.`
    );
  const attachments = new Map<string, Blob>();
  const files = new Map<string, ArtifactFile>();
  const texts: { path: string; text: string; size: number; stored: () => Promise<ArtifactFile> }[] =
    [];
  let size = 64;
  for (const path of names) {
    const issue = pathIssue(path);
    if (issue) throw new StudioProblem(`${path}: ${issue}`);
    const bytes = await read(path);
    if (bytes.length > MAX_FILE)
      throw new StudioProblem(
        `${path} has ${mib(bytes.length)}. A file in Studio can have 64 MiB. Upload the finished file as a version instead.`
      );
    const stored = async (): Promise<ArtifactFile> => {
      const sha256 = hex(await crypto.subtle.digest('SHA-256', bytes as BufferSource));
      attachments.set(sha256, new Blob([bytes as BlobPart]));
      return { path, sha256 };
    };
    const text = !bytes.length ? '' : isTextFile(path) ? decoded(bytes) : null;
    if (text === null) {
      const file = await stored();
      size += sizeIn(file);
      files.set(path, file);
    } else texts.push({ path, text, size: sizeIn({ path, text }), stored });
  }
  // What doesn't fit is kept as it is, the largest first. It plays the same and can't be edited here.
  const first = ({ path }: { path: string }) => (path === CONTENTS || path === SOURCE_LIST ? 0 : 1);
  texts.sort((a, b) => first(a) - first(b) || a.size - b.size);
  let rest = texts.length;
  for (const { path, text, size: length, stored } of texts) {
    rest--;
    const fits = size + length + rest * 400 < MAX_DRAFT - ROOM || !first({ path }) || !text;
    const file = fits ? { path, text } : await stored();
    size += fits ? length : sizeIn(file);
    files.set(path, file);
  }
  const project = { files: names.map((name) => files.get(name)!) };
  if (!isProject(project))
    throw new StudioProblem(
      'Two of its files have the same name in another case, or a file and a folder do.'
    );
  return { project, attachments };
}

function decoded(bytes: Uint8Array): string | null {
  if (bytes.length > MAX_DRAFT) return null;
  try {
    const text = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes);
    return text.includes('\0') ? null : text;
  } catch {
    return null;
  }
}

/** Files that somebody adds to a project. */
export const readFiles = async (files: readonly NamedFile[]): Promise<Omit<Opened, 'leftOut'>> => {
  const byName = new Map(files.map(({ name, content }) => [name.normalize('NFC'), content]));
  return collect([...byName.keys()], (name) => bytesOf(byName.get(name)!));
};

/** The same files without the place, the names, the serial numbers and the folders that they have beside what they show (SEC-23). */
export async function cleanFiles(files: readonly NamedFile[]): Promise<Omit<Opened, 'leftOut'>> {
  const clean = new Map<string, Uint8Array>();
  for (const { name, content } of files) {
    const bytes = withoutDetails(name, await bytesOf(content));
    if (!bytes)
      throw new StudioProblem(
        `${name}: this can’t be taken out here without harm to the file. Use a copy that doesn’t have it.`
      );
    clean.set(name, bytes);
  }
  return collect([...clean.keys()], async (name) => clean.get(name)!);
}

const bytesOf = async (content: Blob | string): Promise<Uint8Array> =>
  typeof content === 'string' ? encode(content) : new Uint8Array(await content.arrayBuffer());

/** Opens an `.ayr` file. Signatures in `META-INF/` stay behind: they are about the file as it was. */
export async function openFile(file: Blob): Promise<Opened> {
  try {
    const ayr = await open(file);
    const all = [...ayr.entries.keys()].filter((name) => name !== 'mimetype');
    const leftOut = all.filter((name) => name.startsWith('META-INF/'));
    const names = all.filter((name) => !leftOut.includes(name));
    return { ...(await collect(names, (name) => ayr.read(name))), leftOut };
  } catch (error) {
    if (!(error instanceof Refused)) throw error;
    const more = error.problems.length - 1;
    throw new StudioProblem(
      // Its number in the specification is for people who write programs.
      `This file can’t be opened. ${error.message.replace(/ \[[A-Z]+-\d+\]$/, '')}` +
        (more > 0
          ? ` There ${more === 1 ? 'is one more problem' : `are ${more} more problems`}.`
          : '')
    );
  }
}

/**
 * Opens a folder: an unpacked work, the files of a web page, a Godot project, or a web project that has to be built. What has
 * to be built goes into `source/`, and what `ayr.json` names beside it to where the work has it.
 */
export async function openFolder(
  files: readonly NamedFile[],
  { title, maker }: { title: string; maker: string }
): Promise<Opened> {
  const all = new Map(files.map((file) => [file.name.normalize('NFC'), file.content]));
  const has = (pattern: RegExp) => [...all.keys()].some((name) => pattern.test(name));
  const kind = all.has('project.godot')
    ? 'godot'
    : !all.has(SOURCE_LIST) &&
        has(/^(?:src\/.*\.tsx?|[^/]*\.tsx?|tsconfig\.json|vite\.config\.[cm]?[jt]s)$/)
      ? WEB_BUILD
      : null;
  const leftOut: string[] = [];
  const unwanted = (name: string) =>
    kind === WEB_BUILD &&
    /^(?:package(?:-lock)?\.json|tsconfig[^/]*\.json|vite\.config\.[cm]?[jt]s|dist\/.*)$/.test(
      name
    );
  for (const name of [...all.keys()]) {
    const wanted = kind === 'godot' && /(?:^|\/)\.gdignore$/.test(name);
    if (!wanted && (isLeftOver(name) || unwanted(name) || pathIssue(name))) {
      all.delete(name);
      leftOut.push(name);
    }
  }
  const said = all.get(CONTENTS);
  let list = said === undefined ? null : parseList(decoded(await bytesOf(said)) ?? '');
  if (said !== undefined && !list)
    throw new StudioProblem('The ayr.json in this folder can’t be read as JSON.');
  if (!list) {
    const pages = [...all.keys()].filter((name) => /^[^/]+\.html?$/i.test(name));
    if (!kind && !pages.length)
      throw new StudioProblem(
        'There is no page in this folder. Choose the folder that has index.html, project.godot or ayr.json in it.'
      );
    list = newContents(title, maker);
    if (!kind && !pages.includes('index.html')) list['entry'] = pages[0];
    all.set(CONTENTS, printList(list));
  }
  if (kind) {
    const beside = new Set([
      CONTENTS,
      ...besidePages(list),
      ...listsIn(list, 'files').map((file) => textIn(file, 'path')),
      ...listsIn(list, 'previews').flatMap((preview) => textsIn(preview, 'files')),
    ]);
    for (const [name, content] of [...all])
      if (!beside.has(name)) {
        all.delete(name);
        all.set(SOURCE + name, content);
      }
    const hidden = [...all.keys()]
      .filter(isLeftOver)
      .map((name) => ({ path: name.slice(SOURCE.length) }));
    all.set(
      SOURCE_LIST,
      printList({
        kind,
        ...(kind === 'godot' && { tool: { name: 'Godot' } }),
        [BUILD]: { files: [] },
        files: hidden,
      })
    );
  }
  const opened = await collect([...all.keys()], (name) => bytesOf(all.get(name)!));
  return { ...opened, leftOut };
}

/** How a text is written in the files of a template that have the title or the maker in them. */
const WRITTEN: Record<string, (text: string) => string> = {
  html: inHtml,
  json: (text) => JSON.stringify(text).slice(1, -1),
  godot: (text) => JSON.stringify(text).slice(1, -1),
};

/** Starts a work from one of Ayrport's templates (scripts/downloads.mjs), under its own title and maker. */
export async function openTemplate(
  template: Blob,
  about: { title: string; maker: string }
): Promise<Opened> {
  const { unzipSync } = await import('fflate');
  const entries = unzipSync(new Uint8Array(await template.arrayBuffer()));
  const list = parseList(decoded(entries[CONTENTS]) ?? '')!;
  const own = [
    [textIn(list, 'title'), about.title],
    [textIn(listsIn(list, 'creators')[0], 'name'), about.maker],
  ];
  return openFolder(
    Object.entries(entries).map(([name, bytes]) => {
      const written = WRITTEN[name.slice(name.lastIndexOf('.') + 1)];
      if (!written) return { name, content: new Blob([bytes as BlobPart]) };
      const content = own.reduce(
        (text, [before, now]) => text.replaceAll(written(before), () => written(now)),
        decoded(bytes)!
      );
      return { name, content };
    }),
    about
  );
}

/** The files that a contents list names besides what plays: the cover, texts of licenses, transcripts. */
const besidePages = (list: List): string[] =>
  [
    textIn(listIn(list, 'cover'), 'file'),
    textIn(listIn(list, 'license'), 'file'),
    ...listsIn(list, 'files').flatMap((file) => [
      textIn(file, 'transcript'),
      textIn(listIn(file, 'license'), 'file'),
    ]),
  ].filter(Boolean);

const drafted = (files: readonly NamedFile[]): DraftFile[] =>
  files.map(({ name, content }) => ({
    name,
    read: () => bytesOf(content),
  }));

const checkedOf = ({ ok, problems, fingerprint, sourceFiles, leftOut }: Draft): Checked => ({
  ok,
  problems,
  fingerprint,
  sourceFiles,
  leftOut,
});

export const checkFiles = async (files: readonly NamedFile[], options: Packing): Promise<Checked> =>
  checkedOf(await checkDraft(drafted(files), options));

export async function packFiles(
  files: readonly NamedFile[],
  options: Packing
): Promise<PackedFile> {
  const { parts, ...draft } = await pack(drafted(files), options);
  return {
    ...checkedOf(draft),
    file: parts && new Blob(parts as BlobPart[], { type: 'application/vnd.ayrport.ayr+zip' }),
  };
}

/**
 * A project with what the builder made of it, in the place of what it made last time. `ayr.json` is the builder's when it sends one:
 * the format's add-on for Godot completes it.
 */
export async function withBuild(
  project: ArtifactProject,
  output: Blob,
  from: string
): Promise<Omit<Opened, 'leftOut'>> {
  const before = buildOf(project);
  if (!before) throw new StudioProblem('There is nothing to build.');
  const { unzipSync } = await import('fflate');
  // The gateway answers with stored entries only. Names and sizes are looked at before the content of any.
  const entries = unzipSync(new Uint8Array(await output.arrayBuffer()), {
    filter: ({ name, compression, size, originalSize }) => {
      if (
        compression !== 0 ||
        size !== originalSize ||
        size > MAX_FILE ||
        pathIssue(name) ||
        name.startsWith(SOURCE)
      )
        throw new StudioProblem('The build made something that a work can’t have.');
      return true;
    },
  });
  const names = Object.keys(entries);
  const { project: made, attachments } = await collect(names, async (name) => entries[name]);
  const isMade = (path: string) => before.made.includes(path) && !path.startsWith(SOURCE);
  // A finished file from elsewhere doesn't say what was built. Then it is all but what its list names besides the pages.
  const source = parseList(textOf(project, SOURCE_LIST)!)!;
  const named = new Set(besidePages(parseList(textOf(project, CONTENTS) ?? '') ?? {}));
  const own = new Set(
    project.files
      .map(({ path }) => path)
      .filter((path) => !isMade(path) && (BUILD in source || named.has(path)))
  );
  // What the last build made and this one doesn't is gone, also from what ayr.json says about files.
  const rest = before.made.reduce(
    (now, path) =>
      isMade(path) && !names.includes(path) && now.files.some((file) => file.path === path)
        ? removeFile(now, path)
        : now,
    project
  );
  const list = {
    ...source,
    [BUILD]: { from, files: names.filter((name) => !own.has(name)).sort() },
  };
  const built: ArtifactProject = {
    files: [
      ...rest.files
        .filter(({ path }) => !names.includes(path))
        .map((file) =>
          file.path === SOURCE_LIST ? { path: SOURCE_LIST, text: printList(list) } : file
        ),
      ...made.files,
    ],
  };
  const next = sayWhoMade(built, list[BUILD].files, project);
  if (!isProject(next))
    throw new StudioProblem(
      'What the build made and the source together are more than a draft can have.'
    );
  return { project: next, attachments };
}

/**
 * Code that is built from what a model wrote, wholly or in part, says so too (LIST-13), for as long as there is such a part. A picture or a
 * sound that comes through a build as it is takes along what the source says about it. While it stays the same, what somebody wrote about
 * the copy itself counts.
 * @param last The project as it was before this build.
 */
function sayWhoMade(
  project: ArtifactProject,
  built: readonly string[],
  last: ArtifactProject
): ArtifactProject {
  const text = textOf(project, CONTENTS);
  const before = parseList(text ?? '');
  const source = parseList(textOf(project, SOURCE_LIST) ?? '');
  if (text === null || !before || !source) return project;
  // Studio built it last time too, so a mark on its code is Studio's.
  const again = BUILD in (parseList(textOf(last, SOURCE_LIST) ?? '') ?? {});
  const said = (path: string) => fileIn(source, path.slice(SOURCE.length));
  const sources = project.files.filter(({ path }) => path.startsWith(SOURCE));
  const byAi = sources.filter(({ path }) => AI.has(textIn(said(path), 'digitalSourceType')));
  // Of two that are the same, the one that something is said about counts.
  const whole = new Map(
    [...sources.filter(({ path }) => !said(path)), ...sources.filter(({ path }) => said(path))].map(
      (file) => [contentOf(file), file.path]
    )
  );
  let list = before;
  for (const path of built) {
    const now = markIn(before, path);
    const [file, old] = [project, last].map(({ files }) => files.find((one) => one.path === path));
    const same = contentOf(file) === contentOf(old);
    const from = whole.get(contentOf(file));
    if (from && said(from)) {
      const about = { ...said(from) };
      delete about['path'];
      // Its words were copied too, or they stay with the source.
      const words = inWork(SOURCE + textIn(about, 'transcript'));
      list = withFile(list, path, {
        ...about,
        transcript: built.includes(words) ? words : undefined,
        ...(same && fileIn(before, path)),
        digitalSourceType: textIn(about, 'digitalSourceType') || (same ? now : ''),
      });
    } else if (!now || (again && AI.has(now))) {
      const code = /\.(html|m?js|css|pck)$/.test(path);
      // A package has the pictures and sounds in it as well.
      // What the build only copied is what it was.
      const byModel = !from && code && byAi.some((one) => path.endsWith('.pck') || 'text' in one);
      if (code || !same) list = withMarks(list, new Map([[path, byModel ? PARTLY_BY_AI : '']]));
    }
  }
  return list === before
    ? project
    : putFile(project, { path: CONTENTS, text: printList(list, text) });
}
const AI = new Set([BY_AI, PARTLY_BY_AI]);

export type { Problem };
