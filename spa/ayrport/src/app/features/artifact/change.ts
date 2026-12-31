import { type List, markIn, marksIn, parseList, printList, textIn, withMarks } from './contents';
import { mergeText } from './lines';
import { mediaKind } from './media-type';
import {
  type ArtifactProject,
  CONTENTS,
  LISTS,
  SOURCE_LIST,
  SOURCE,
  aboutFile,
  listFor,
  putFile,
  textOf,
} from './project';

/** A text file before and after a change. Null: there was none, or there is none any more. */
export interface FileChange {
  path: string;
  before: string | null;
  after: string | null;
}

/** The file that somebody has open, and the lines that they selected in it. */
export interface OpenFile {
  path: string;
  from?: number;
  to?: number;
}

/** What the person and the AI model have agreed on. */
export const PLAN = SOURCE + 'plan.md';

export const reversed = (changes: readonly FileChange[]): FileChange[] =>
  changes.map(({ path, before, after }) => ({ path, before: after, after: before }));

/** What a list in this project says about who made a file. */
export function madeBy(project: ArtifactProject | null, path: string): string {
  return textIn(aboutFile(project, path), 'digitalSourceType');
}

/** What a change says about who made a file, before it and after it. Null: that is the same. */
export function madeIn(
  changes: readonly FileChange[],
  path: string
): { before: string; after: string } | null {
  const [name, folder] = listFor(path);
  const list = changes.find((change) => change.path === name);
  if (!list) return null;
  const [before, after] = [list.before, list.after].map((text) =>
    markIn(parseList(text ?? ''), path.slice(folder.length))
  );
  return before === after ? null : { before, after };
}

/**
 * The project with this change, all or nothing. What somebody has written since stays. Where that is about the same lines,
 * `clashes` names the files and the project stays as it is. The files in `whole` become what the change says, whatever is in
 * them. Who made a file isn't a question of lines: `made` says it for the files of the change, and it stays for the others.
 */
export function takeIn(
  project: ArtifactProject,
  changes: readonly FileChange[],
  whole: readonly string[] = [],
  made: ReadonlyMap<string, string> = new Map()
): { project: ArtifactProject; clashes: string[] } {
  const clashes: string[] = [];
  let next = project;
  for (const { path, before, after } of changes) {
    const file = project.files.find((one) => one.path === path);
    const now = !file ? null : 'text' in file ? file.text : undefined;
    const merged = merge({ path, before, after }, now, whole.includes(path));
    if (merged === undefined) clashes.push(path);
    else if (merged === null) next = { files: next.files.filter((one) => one.path !== path) };
    else if (merged !== now) next = putFile(next, { path, text: merged });
  }
  if (clashes.length) return { project, clashes };
  for (const [name, folder] of LISTS) {
    const text = textOf(next, name);
    const list = parseList(text ?? '');
    if (text === null || !list) continue;
    const marks = [...made]
      .filter(([path]) => listFor(path)[0] === name)
      .map(([path, mark]) => {
        const there = next.files.some((one) => one.path === path);
        return [path.slice(folder.length), there ? mark : ''] as const;
      });
    const said = withMarks(list, new Map(marks));
    if (said !== list) next = putFile(next, { path: name, text: printList(said, text) });
  }
  return { project: next, clashes };
}

/** @param now Undefined: it isn't a text any more. */
function merge(
  { path, before, after }: FileChange,
  now: string | null | undefined,
  whole: boolean
): string | null | undefined {
  if (now === before || now === after) return after;
  const lists = LISTS.some(([name]) => name === path)
    ? [before, now, after].map((text) => parseList(text ?? '')).filter((list) => list !== null)
    : [];
  if (lists.length === 3) return mergeLists(lists, now!, whole);
  if (whole) return after;
  if (before === null || now === null || now === undefined || after === null) return undefined;
  return mergeText(before, now, after) ?? undefined;
}

/** What the lists say besides who made each file: that is in all three as it is in the second. */
function mergeLists(lists: readonly List[], now: string, whole: boolean): string | undefined {
  const marks = marksIn(lists[1]);
  const [before, mine, after] = lists.map((list) => {
    const others = [...marksIn(list).keys()].filter((path) => !marks.has(path));
    return printList(
      withMarks(list, new Map([...others.map((path) => [path, ''] as const), ...marks]))
    );
  });
  const merged = whole ? after : mergeText(before, mine, after);
  if (merged === mine) return now;
  const list = parseList(merged ?? '');
  return list ? printList(list, now) : undefined;
}

/** There is nothing yet but what the work is called, a plan, and pictures and recordings for it with their words. A project that has to be built is more, also before its first build. */
export const isIdea = (project: ArtifactProject | null): boolean => {
  const entry = textIn(parseList(textOf(project, CONTENTS) ?? ''), 'entry');
  return !!project?.files.every(
    ({ path }) =>
      OF_AN_IDEA.has(path) ||
      (path !== entry && !path.startsWith(SOURCE) && (!!mediaKind(path) || /\.txt$/i.test(path)))
  );
};
const OF_AN_IDEA = new Set([CONTENTS, SOURCE_LIST, PLAN, SOURCE + 'route.json']);

const asked = (question: string) => `**${question.replace(/\s+/g, ' ')}** `;

/** What the plan says to a question of the model, or an empty text. */
export function answerIn(plan: string | null, question: string): string {
  const line = plan?.split('\n').find((one) => one.startsWith(asked(question)));
  return line?.slice(asked(question).length).trim() ?? '';
}

/** The plan without what it says to a question. */
export const withoutAnswer = (plan: string | null, question: string): string =>
  (plan ?? '')
    .split('\n')
    .filter((line) => !line.startsWith(asked(question)))
    .join('\n')
    .trimEnd();

/** The project with an answer in its plan, in the place of another one to the same question. */
export function withAnswer(
  project: ArtifactProject,
  question: string,
  answer: string
): ArtifactProject {
  const plan = withoutAnswer(textOf(project, PLAN), question);
  return putFile(project, { path: PLAN, text: `${plan}\n\n${asked(question)}${answer}\n` });
}
