/** One place where two texts differ, by their lines. */
export interface Hunk {
  /** Where it begins in the first text, counted from 0. */
  at: number;
  removed: string[];
  added: string[];
}

/** Beyond that the lines between the first and the last difference count as one. The server counts alike (`Lines.cs`). */
const MAX_CELLS = 16_000_000;

/** The lines of a text, each with its line break. */
const linesOf = (text: string): string[] => text.match(/[^\n]*\n|[^\n]+$/g) ?? [];

/** What makes the second text of the first. */
export function hunksOf(before: string, after: string): Hunk[] {
  const [old, now] = [linesOf(before), linesOf(after)];
  let start = 0;
  while (start < old.length && start < now.length && old[start] === now[start]) start++;
  let end = 0;
  while (
    end < old.length - start &&
    end < now.length - start &&
    old[old.length - 1 - end] === now[now.length - 1 - end]
  )
    end++;
  const [rows, columns] = [old.length - start - end, now.length - start - end];
  if (!rows && !columns) return [];
  if (!rows || !columns || rows * columns > MAX_CELLS)
    return [
      {
        at: start,
        removed: old.slice(start, start + rows),
        added: now.slice(start, start + columns),
      },
    ];
  // How many lines the rest of both have in common, from each place on. Two rows are enough, and the way through them.
  const down = new Uint8Array(rows * columns);
  let below = new Uint32Array(columns + 1);
  for (let i = rows - 1; i >= 0; i--) {
    const row = new Uint32Array(columns + 1);
    for (let j = columns - 1; j >= 0; j--) {
      const same = old[start + i] === now[start + j];
      const goesDown = below[j] >= row[j + 1];
      down[i * columns + j] = same ? 2 : goesDown ? 1 : 0;
      row[j] = same ? below[j + 1] + 1 : goesDown ? below[j] : row[j + 1];
    }
    below = row;
  }
  const hunks: Hunk[] = [];
  let open: Hunk | null = null;
  for (let i = 0, j = 0; i < rows || j < columns;) {
    const step = i === rows ? 0 : j === columns ? 1 : down[i * columns + j];
    if (step === 2) {
      open = null;
      i++;
      j++;
      continue;
    }
    if (!open) hunks.push((open = { at: start + i, removed: [], added: [] }));
    if (step) open.removed.push(old[start + i++]);
    else open.added.push(now[start + j++]);
  }
  return hunks;
}

const alike = (one: Hunk, other: Hunk) =>
  one.at === other.at &&
  one.removed.length === other.removed.length &&
  one.added.join('') === other.added.join('');

/** Both change the same lines. For lines that one of them only adds, the lines beside them count too: which comes first? */
function clash(one: Hunk, other: Hunk): boolean {
  const beside = one.removed.length && other.removed.length ? 0 : 1;
  return (
    one.at < other.at + other.removed.length + beside &&
    other.at < one.at + one.removed.length + beside
  );
}

/**
 * What two people made of the same text, in one: both changes, each in its place. Null when they changed the same lines,
 * because then only a person knows what it should be.
 */
export function mergeText(base: string, mine: string, theirs: string): string | null {
  if (mine === theirs || base === theirs) return mine;
  if (base === mine) return theirs;
  const own = hunksOf(base, mine);
  const others = hunksOf(base, theirs).filter((hunk) => !own.some((one) => alike(one, hunk)));
  if (others.some((hunk) => own.some((one) => clash(one, hunk)))) return null;
  const lines = linesOf(base);
  let text = '';
  let at = 0;
  for (const { at: place, removed, added } of [...own, ...others].sort((a, b) => a.at - b.at)) {
    text += lines.slice(at, place).join('') + added.join('');
    at = place + removed.length;
  }
  return text + lines.slice(at).join('');
}

/** A line as it is shown: what is gone, what is new, or what is around a change. */
export interface ShownLine {
  sign: '' | '+' | '−';
  /** In the text that is there now, or in the one before for a line that is gone. */
  number: number;
  text: string;
}

const AROUND = 2;

/** The changes of a file in parts, each with the lines around it. */
export function shownChanges(before: string, after: string): ShownLine[][] {
  const lines = linesOf(before);
  const hunks = hunksOf(before, after);
  const parts: ShownLine[][] = [];
  let shift = 0;
  let shown = 0;
  hunks.forEach(({ at, removed, added }, index) => {
    const from = Math.max(at - AROUND, shown);
    if (!index || from > shown) parts.push([]);
    const show = (sign: ShownLine['sign'], number: number, text: string) =>
      parts[parts.length - 1].push({ sign, number: number + 1, text: text.replace(/\r?\n$/, '') });
    for (let i = from; i < at; i++) show('', i + shift, lines[i]);
    removed.forEach((text, i) => show('−', at + i, text));
    added.forEach((text, i) => show('+', at + shift + i, text));
    const end = at + removed.length;
    shift += added.length - removed.length;
    shown = Math.min(end + AROUND, hunks[index + 1]?.at ?? lines.length);
    for (let i = end; i < shown; i++) show('', i + shift, lines[i]);
  });
  return parts;
}
