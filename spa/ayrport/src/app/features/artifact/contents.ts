/**
 * `ayr.json` while somebody writes it. It can have anything in it, or be wrong, so each reading looks at what is there. A
 * change keeps every member that it isn't about, also those that nobody here knows (VER-6).
 */
export type List = Record<string, unknown>;

export const isList = (value: unknown): value is List =>
  !!value && typeof value === 'object' && !Array.isArray(value);

export function parseList(text: string): List | null {
  try {
    const value: unknown = JSON.parse(text);
    return isList(value) ? value : null;
  } catch {
    return null;
  }
}

/** As text again, on one line where it was on one. */
export const printList = (list: List, before = '\n'): string =>
  before.trim().includes('\n') || !before.trim()
    ? JSON.stringify(list, null, 2) + '\n'
    : JSON.stringify(list);

export const textIn = (list: List | null | undefined, name: string): string => {
  const value = list?.[name];
  return typeof value === 'string' ? value : '';
};
export const textsIn = (list: List | null | undefined, name: string): string[] => {
  const value = list?.[name];
  return Array.isArray(value) ? value.filter((text) => typeof text === 'string') : [];
};
export const listIn = (list: List | null | undefined, name: string): List => {
  const value = list?.[name];
  return isList(value) ? value : {};
};
export const listsIn = (list: List | null | undefined, name: string): List[] => {
  const value = list?.[name];
  return Array.isArray(value) ? value.filter(isList) : [];
};

/** The members of a new `ayr.json`. Whom it is for and how it can be used only its maker knows (ACC-3). */
export const newContents = (title: string, maker: string): List => ({
  format: '0.9',
  id: crypto.randomUUID(),
  version: '1.0.0',
  title,
  description: '',
  language: 'en',
  creators: [{ name: maker }],
  entry: 'index.html',
  content: { audience: 'unknown', notes: [] },
  accessibility: { features: ['unknown'], hazards: ['unknown'], controls: ['unknown'] },
});

/** The list with these members changed. One that is `undefined`, an empty text or an empty list goes, unless it has to be there. */
export function withMembers(list: List, change: List): List {
  const next = { ...list, ...change };
  for (const [name, value] of Object.entries(change))
    if (
      value === undefined ||
      (value === '' && !NEEDED.has(name)) ||
      (isEmpty(value) && name !== 'notes')
    )
      delete next[name];
  return next;
}
const NEEDED = new Set(['title', 'description', 'language', 'version', 'name', 'alt', 'file']);
const isEmpty = (value: unknown) =>
  Array.isArray(value) ? !value.length : isList(value) && !Object.keys(value).length;

/** What the list of files says about one of them, with a change. What a program finds out by itself (its size, its SHA-256) goes. */
export function withFile(list: List, path: string, change: List): List {
  const files = listsIn(list, 'files');
  const at = files.findIndex((file) => file['path'] === path);
  const next = withMembers(at < 0 ? { path } : files[at], change);
  return {
    ...list,
    files: at < 0 ? [...files, next] : files.map((file, i) => (i === at ? next : file)),
  };
}

/** The work with this picture on its page and in lists. */
export const withCover = (list: List, file: string, alt: string): List => ({
  ...list,
  cover: { ...listIn(list, 'cover'), file, alt },
});

export const fileIn = (list: List | null, path: string): List | undefined =>
  listsIn(list, 'files').find((file) => file['path'] === path);

/** How a file was made, in a word of the IPTC (LIST-13). */
const MARK = 'digitalSourceType';
export const markIn = (list: List | null, path: string): string => textIn(fileIn(list, path), MARK);

/** The list with these marks and the others that it has. Of a file that has nothing else said about it, an empty one takes the entry along. */
export function withMarks(list: List, marks: ReadonlyMap<string, string>): List {
  // What goes comes last, so that the list of files stays in its place.
  const all = [...marks].sort(([, one], [, other]) => Number(!one) - Number(!other));
  return all.reduce((now, [path, mark]) => {
    if (markIn(now, path) === mark) return now;
    const next = withFile(now, path, { [MARK]: mark });
    if (mark || Object.keys(fileIn(next, path)!).length > 1) return next;
    return withMembers(next, {
      files: listsIn(next, 'files').filter((file) => file['path'] !== path),
    });
  }, list);
}

/** Each file that a list has a mark for. */
export const marksIn = (list: List): Map<string, string> =>
  new Map(
    listsIn(list, 'files')
      .filter((file) => textIn(file, 'path') && textIn(file, MARK))
      .map((file) => [textIn(file, 'path'), textIn(file, MARK)])
  );

/** Whether a list names this file, without reading all of it. */
export const isLinked = (text: string, path: string): boolean =>
  text.includes(JSON.stringify(path).slice(1, -1));

/** The page in an address such as `index.html?level=2`. */
const pageOf = (entry: string) => entry.replace(/[?#].*$/s, '');

/** Follows a file to its new name, or takes out what was said about it when it is gone. */
export function moveInContents(list: List, from: string, to: string | null): List {
  const license = (value: unknown) =>
    isList(value) && value['file'] === from ? withMembers(value, { file: to ?? undefined }) : value;
  const address = (value: unknown) =>
    to !== null && typeof value === 'string' && pageOf(value) === from
      ? to + value.slice(from.length)
      : value;
  const next: List = { ...list };
  if (Array.isArray(list['files']))
    next['files'] = list['files'].flatMap((file) => {
      if (!isList(file)) return [file];
      if (file['path'] === from && to === null) return [];
      const moved: List = { ...file };
      if (file['path'] === from) moved['path'] = to;
      if (file['transcript'] === from) {
        if (to === null) delete moved['transcript'];
        else moved['transcript'] = to;
      }
      if ('license' in file) moved['license'] = license(file['license']);
      return [moved];
    });
  const cover = list['cover'];
  if (isList(cover) && cover['file'] === from) {
    if (to === null) delete next['cover'];
    else next['cover'] = { ...cover, file: to };
  }
  if ('license' in list) next['license'] = license(list['license']);
  if ('entry' in list) next['entry'] = address(list['entry']);
  for (const name of ['chapters', 'previews'] as const)
    if (Array.isArray(list[name]))
      next[name] = list[name].map((part) => {
        if (!isList(part)) return part;
        const moved: List = { ...part };
        if ('entry' in part) moved['entry'] = address(part['entry']);
        if (Array.isArray(part['files'])) {
          const files = part['files'].flatMap((path) =>
            path !== from ? [path] : to === null ? [] : [to]
          );
          if (files.length) moved['files'] = files;
          else delete moved['files'];
        }
        return moved;
      });
  return next;
}

/** The next version after this one, for a change that isn't large. */
export function nextVersion(version: string): string {
  const [, first, second, third] = /^(\d+)\.(\d+)\.(\d+)/.exec(version) ?? [];
  if (third === undefined) return '1.0.0';
  // 2.0.0-beta comes before 2.0.0.
  return version.includes('-')
    ? `${first}.${second}.${third}`
    : `${first}.${second}.${Number(third) + 1}`;
}

/** A text for a page that a template or Studio starts. */
export const inHtml = (text: string) =>
  text.replace(/[&<>"']/g, (character) => `&#${character.charCodeAt(0)};`);
