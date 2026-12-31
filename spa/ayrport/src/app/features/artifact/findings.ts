import type { Problem } from './packing';
import { CONTENTS } from './project';

/** The parts of a list that a form is about, as the packer names them, with their words on the page and where they are. */
const PARTS: readonly (readonly [RegExp, string, string])[] = [
  [/^title$/, 'The title', 'listing'],
  [/^description$/, 'What it is about', 'listing'],
  [/^cover$/, 'The cover', 'listing'],
  [/^cover\.alt$/, 'What is in the picture of the cover', 'listing'],
  [/^translations\.(.+)\.title$/, 'A title in another language', 'listing'],
  [/^translations\./, 'A text in another language', 'listing'],
  [/^(?:cover|color|language|homepage|tags|categories|action)\b/, '', 'listing'],
  [/^creators(?:\[\d+\]\.name)?$/, 'The name of who made it', 'credits'],
  [/^basedOn\[\d+\]\.title$/, 'The title of a work that it was made from', 'credits'],
  [/^basedOn\[\d+\]\.creators/, 'The maker of a work that it was made from', 'credits'],
  [/^license$/, 'The license', 'credits'],
  [/^(?:creators|copyright|license|basedOn)\b/, '', 'credits'],
  [/^version$/, 'The version', 'new-version'],
  [/^(?:version|changes)\b/, '', 'new-version'],
  [/^(?:content|accessibility|display|requires|uses)\b/, '', 'before'],
];

export interface Finding {
  problem: Problem;
  text: string;
  /** The part of the page where it is put right. */
  section: string;
  /** The file that it is about, which under `make` is open in the editor. */
  file: string | null;
}

/** What the packer found, in the words of the forms where there is one. */
export function findingOf(problem: Problem): Finding {
  const { message, entry, rule } = problem;
  const [, name = ''] = /^"([^"]+)"/.exec(message) ?? [];
  const part = entry === CONTENTS ? PARTS.find(([pattern]) => pattern.test(name)) : undefined;
  if (part) {
    const missing = /^"[^"]+" is (?:missing\.$|""\. )/.test(message);
    return {
      problem,
      text: part[1] && missing ? `${part[1]} is missing.` : message,
      section: part[2],
      file: null,
    };
  }
  if (rule === 'ACC-3')
    return {
      problem,
      text: 'It doesn’t say yet how people can use it, and what could harm them.',
      section: 'before',
      file: null,
    };
  if (rule === 'ACC-4') return { problem, text: message, section: 'pictures', file: entry ?? null };
  return { problem, text: message, section: 'make', file: entry ?? CONTENTS };
}
