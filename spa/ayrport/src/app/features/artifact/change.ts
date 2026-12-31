import { mergeText } from './lines';
import { type ArtifactProject, SOURCE, CONTENTS, putFile, textOf } from './project';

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

/**
 * The project with this change, all or nothing. What somebody has written since stays. Where that is about the same lines,
 * `clashes` names the files and the project stays as it is. The files in `whole` become what the change says, whatever is in
 * them.
 */
export function takeIn(
  project: ArtifactProject,
  changes: readonly FileChange[],
  whole: readonly string[] = []
): { project: ArtifactProject; clashes: string[] } {
  const clashes: string[] = [];
  let next = project;
  for (const { path, before, after } of changes) {
    const file = project.files.find((one) => one.path === path);
    const now = !file ? null : 'text' in file ? file.text : undefined;
    const merged = whole.includes(path) || now === before ? after : merge(before, now, after);
    if (merged === undefined) clashes.push(path);
    else if (merged === null) next = { files: next.files.filter((one) => one.path !== path) };
    else if (merged !== now) next = putFile(next, { path, text: merged });
  }
  return clashes.length ? { project, clashes } : { project: next, clashes };
}

function merge(before: string | null, now: string | null | undefined, after: string | null) {
  if (now === after) return after;
  if (before === null || now === null || now === undefined || after === null) return undefined;
  return mergeText(before, now, after) ?? undefined;
}

/** There is nothing yet but what the work is called and a plan. */
export const isIdea = (project: ArtifactProject | null): boolean =>
  !!project?.files.every(({ path }) => path === CONTENTS || path.startsWith(SOURCE));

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
