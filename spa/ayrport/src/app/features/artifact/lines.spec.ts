import { hunksOf, mergeText, shownChanges } from './lines';

const text = (...lines: string[]) => lines.map((line) => line + '\n').join('');
const ten = Array.from({ length: 10 }, (_, i) => `line ${i + 1}`);
/** The ten lines with some of them changed, by their numbers. */
const changed = (change: Record<number, string[]>) =>
  text(...ten.flatMap((line, i) => change[i + 1] ?? [line]));

describe('Lines of a file', () => {
  it('finds what was changed, added and taken out', () => {
    expect(hunksOf(text(...ten), changed({ 2: ['two'], 5: [], 9: ['line 9', 'new'] }))).toEqual([
      { at: 1, removed: ['line 2\n'], added: ['two\n'] },
      { at: 4, removed: ['line 5\n'], added: [] },
      { at: 9, removed: [], added: ['new\n'] },
    ]);
    expect(hunksOf('', 'a')).toEqual([{ at: 0, removed: [], added: ['a'] }]);
    expect(hunksOf('a', 'a')).toEqual([]);
    expect(hunksOf('a', 'a\n')).toEqual([{ at: 0, removed: ['a'], added: ['a\n'] }]);
  });

  it('puts two changes of a file together', () => {
    const base = text(...ten);
    expect(mergeText(base, changed({ 2: ['mine'] }), changed({ 8: ['theirs', 'more'] }))).toBe(
      changed({ 2: ['mine'], 8: ['theirs', 'more'] })
    );
    // Lines side by side, as the members of a list are.
    expect(mergeText(base, changed({ 2: ['mine'] }), changed({ 3: ['theirs'] }))).toBe(
      changed({ 2: ['mine'], 3: ['theirs'] })
    );
    // One of them is the same.
    expect(mergeText(base, changed({ 2: ['both'] }), changed({ 2: ['both'], 6: ['theirs'] }))).toBe(
      changed({ 2: ['both'], 6: ['theirs'] })
    );
  });

  it('leaves it to a person when both changed the same lines', () => {
    const base = text(...ten);
    expect(mergeText(base, changed({ 2: ['mine'] }), changed({ 2: ['theirs'] }))).toBeNull();
    expect(
      mergeText(base, changed({ 2: ['line 2', 'mine'] }), changed({ 2: ['line 2', 'theirs'] }))
    ).toBeNull();
    expect(mergeText(base, changed({ 2: ['line 2', 'mine'] }), changed({ 3: [] }))).toBeNull();
  });

  it('takes a change back out of a file that went on', () => {
    const before = text(...ten);
    const after = changed({ 3: ['asked for'] });
    const now = changed({ 3: ['asked for'], 9: ['written later'] });
    expect(mergeText(after, now, before)).toBe(changed({ 9: ['written later'] }));
  });

  it('shows a change with the lines around it, and each line once', () => {
    const parts = shownChanges(text(...ten), changed({ 2: ['two'], 4: [], 10: ['ten', 'more'] }));
    expect(
      parts.map((part) => part.map(({ sign, number, text }) => sign + number + ' ' + text))
    ).toEqual([
      ['1 line 1', '−2 line 2', '+2 two', '3 line 3', '−4 line 4', '4 line 5', '5 line 6'],
      ['7 line 8', '8 line 9', '−10 line 10', '+9 ten', '+10 more'],
    ]);
  });

  it('is quick with a large file', () => {
    const large = Array.from({ length: 6000 }, (_, i) => `line ${i}`);
    const other = large.map((line, i) => (i % 2 ? line : `other ${i}`));
    expect(hunksOf(text(...large), text(...other))).toHaveLength(1);
  });
});
