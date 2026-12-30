import type { DraftSnapshot } from '../studio/draft-autosave';
import {
  isProject,
  sourceOnly,
  validPath,
  type ArtifactFile,
  type ArtifactProject,
} from './project';

export interface Scope {
  path: string;
  start?: number;
  end?: number;
}
export interface Proposal {
  requestId: string;
  revision: string;
  releaseRevision: string;
  summary: string;
  edits: { path: string; text: string }[];
}
type Source = Extract<ArtifactFile, { text: string }>;

export function shareable(file: ArtifactFile): file is Source {
  return (
    'text' in file &&
    file.text.length > 0 &&
    validPath(file.path) &&
    !/(^|\/)(dist|node_modules|AGENTS\.md|opencode\.jsonc?)(\/|$)/i.test(file.path) &&
    !/(?:^|[/_.-])(?:env|credentials?|creds|secrets?|private[-_]?key|service[-_]?account)(?:$|[/_.-])/i.test(
      file.path
    )
  );
}

// Textareas collapse CRLF to one code unit. Keep the original line endings outside the requested span.
export function selection(file: Source, editor: HTMLTextAreaElement): Scope | null {
  const { path, text } = file;
  if (!shareable(file) || editor.value !== text.replace(/\r\n?/g, '\n')) return null;
  if (editor.selectionStart === editor.selectionEnd) return { path };
  const offset = (index: number) => {
    let original = 0;
    for (let i = 0; i < index; i++) {
      if (text[original] === '\r' && text[original + 1] === '\n') original++;
      original++;
    }
    return original;
  };
  const scope = { path, start: offset(editor.selectionStart), end: offset(editor.selectionEnd) };
  return excerpt(file, scope) === null ? null : scope;
}

export function excerpt(file: Source, scope: Scope): string | null {
  const { start, end } = scope;
  if (!shareable(file) || file.path !== scope.path) return null;
  if (start === undefined && end === undefined) return file.text;
  if (
    start === undefined ||
    end === undefined ||
    !Number.isInteger(start) ||
    !Number.isInteger(end) ||
    start < 0 ||
    start >= end ||
    end > file.text.length
  )
    return null;
  const text = file.text.slice(start, end);
  return /[\uD800-\uDFFF]/u.test(text) ? null : text;
}

// Highlight the changed span in linear time, keeping common code visible for context.
// Work in code points so highlighting never splits an emoji across DOM nodes.
function changedText(before: string, after: string) {
  const left = Array.from(before),
    right = Array.from(after);
  const limit = Math.min(left.length, right.length);
  let start = 0,
    tail = 0;
  while (start < limit && left[start] === right[start]) start++;
  while (tail < limit - start && left.at(-tail - 1) === right.at(-tail - 1)) tail++;
  return {
    prefix: left.slice(0, start).join(''),
    suffix: left.slice(left.length - tail).join(''),
    removed: left.slice(start, left.length - tail).join(''),
    added: right.slice(start, right.length - tail).join(''),
  };
}

/** Treat proposed edits as inert text. The approved range comes solely from the editor. */
export function review(
  project: ArtifactProject,
  snapshot: DraftSnapshot,
  requestId: string,
  scopes: Scope[],
  proposal: Proposal
) {
  if (
    proposal.requestId !== requestId ||
    proposal.revision !== snapshot.revision ||
    proposal.releaseRevision !== snapshot.releaseRevision ||
    typeof proposal.summary !== 'string' ||
    !Array.isArray(proposal.edits) ||
    !proposal.edits.length ||
    proposal.edits.length > scopes.length
  )
    throw new Error('Invalid proposal');
  const source = sourceOnly(project);
  const byPath = new Map(scopes.map((s) => [s.path, s]));
  const replacements = new Map<string, string>();
  let remaining = 16000;
  const diffs = proposal.edits
    .map(({ path, text }) => {
      const file = source.files.find((f) => f.path === path);
      const scope = byPath.get(path);
      if (
        !file ||
        !shareable(file) ||
        typeof text !== 'string' ||
        (remaining -= text.length) < 0 ||
        !scope ||
        replacements.has(path)
      )
        throw new Error('Unrequested file');
      const before = excerpt(file, scope);
      if (before === null) throw new Error('Invalid selection');
      replacements.set(
        path,
        file.text.slice(0, scope.start ?? 0) + text + file.text.slice(scope.end ?? file.text.length)
      );
      return {
        path,
        before,
        after: text,
        ...changedText(before, text),
        partial: scope.start !== undefined,
      };
    })
    .filter((diff) => diff.before !== diff.after);
  const next = {
    ...source,
    files: source.files.map((file) =>
      replacements.has(file.path) ? { path: file.path, text: replacements.get(file.path)! } : file
    ),
  };
  if (!isProject(next)) throw new Error('Invalid replacement');
  return { summary: proposal.summary, diffs, next, source, snapshot };
}
