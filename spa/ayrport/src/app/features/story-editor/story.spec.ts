import { describe, expect, it } from 'vitest';
import {
  END,
  FOLLOWING,
  insertAfter,
  move,
  newScene,
  problems,
  readingSeconds,
  revisedScene,
  remove,
  write,
  type EditedScene,
  type EditedStory,
} from './story';

const scene = (id: string, next: string, more: Partial<EditedScene> = {}): EditedScene => ({
  ...newScene(next),
  id,
  title: id.toUpperCase(),
  text: `Text of ${id}.`,
  ...more,
});
const choice = (next: string, label = `To ${next}`) => ({ id: `to-${next}`, label, next });
const story = (scenes: EditedScene[], more: Partial<EditedStory> = {}): EditedStory => ({
  formatVersion: 1,
  id: 'a-story',
  title: 'A story',
  language: 'en',
  excerpts: [],
  ...more,
  scenes,
});
/** Which scene each one leads to, as readers go through them. */
const ways = (scenes: EditedScene[]) =>
  write(story(scenes)).scenes.map(({ id, next, choices }) =>
    [id, ...(choices?.map((one) => one.next || '?') ?? [next ?? 'end'])].join(' ')
  );
const texts = (edited: EditedStory) => problems(edited, new Set()).map((problem) => problem.text);
const sequence = [scene('a', FOLLOWING), scene('b', FOLLOWING), scene('c', END)];

describe('the scenes of a story', () => {
  it('puts a new scene in the way the reader takes', () => {
    const middle = insertAfter(sequence, 'a');
    expect(ways(middle.scenes)).toEqual([`a ${middle.id}`, `${middle.id} b`, 'b c', 'c end']);

    const last = insertAfter(sequence, 'c');
    expect(ways(last.scenes)).toEqual(['a b', 'b c', `c ${last.id}`, `${last.id} end`]);
  });

  it('keeps the choices of the scene a new one follows', () => {
    const branch = [
      scene('a', END, { choices: [choice('b'), choice('c')] }),
      scene('b', END),
      scene('c', END),
    ];
    const added = insertAfter(branch, 'a');
    expect(ways(added.scenes)).toEqual(['a b c', `${added.id} b`, 'b end', 'c end']);
  });

  it('closes the gap when a scene is deleted', () => {
    expect(ways(remove(sequence, 'b'))).toEqual(['a c', 'c end']);
    expect(ways(remove(sequence, 'c'))).toEqual(['a b', 'b end']);
    expect(ways(remove(sequence, 'a'))).toEqual(['b c', 'c end']);

    const jump = [scene('a', 'c'), scene('b', END), scene('c', 'd'), scene('d', END)];
    expect(ways(remove(jump, 'c'))).toEqual(['a d', 'b end', 'd end']);
  });

  it('asks for a new end of a choice whose scene is deleted', () => {
    const branch = [
      scene('a', END, { choices: [choice('b'), choice('c')] }),
      scene('b', END),
      scene('c', END),
    ];
    const left = remove(branch, 'c');
    expect(ways(left)).toEqual(['a b ?', 'b end']);
    expect(texts(story(left))).toEqual(['“A”: choose where “To c” leads.']);
  });

  it('changes the reading order with the list', () => {
    expect(ways(move(sequence, 'c', -1))).toEqual(['a c', 'c b', 'b end']);
    expect(ways(move(sequence, 'a', 1))).toEqual(['b a', 'a c', 'c end']);
    expect(move(sequence, 'a', -1)).toBe(sequence);
    expect(move(sequence, 'c', 1)).toBe(sequence);
  });
});

describe('what a story still needs', () => {
  it('names the scene and what to do', () => {
    const [first] = sequence;
    expect(texts(story([{ ...first, title: ' ', text: '' }, sequence[1], sequence[2]]))).toEqual([
      'Scene 1: give it a title.',
      'Scene 1: write its text.',
    ]);
    expect(texts(story([scene('a', END), scene('b', END)]))).toEqual([
      '“B”: nobody can reach it. Let another scene or a choice lead to it, or delete it.',
    ]);
    expect(texts(story([scene('a', FOLLOWING), scene('b', FOLLOWING), scene('c', 'b')]))).toEqual([
      '“B” → “C” → “B”: a story only moves forward. Let one of these lead somewhere else.',
    ]);
  });

  it('asks what a picture shows, and only then', () => {
    const picture = scene('a', END, { image: 'art/moon.webp' });
    expect(problems(story([picture]), new Set(['art/moon.webp']))).toEqual([
      { scene: 'a', text: '“A”: describe the picture for readers who can’t see it.' },
    ]);
    expect(texts(story([scene('a', END)]))).toEqual([]);
    expect(write(story([scene('a', END)])).scenes[0].description).toBe('A');
  });

  it('counts an excerpt from its scenes', () => {
    const excerpt = { slug: 'taste', title: 'A taste', first: 'a', last: 'b', routeId: '' };
    const made = write(story(sequence, { excerpts: [excerpt] })).excerpts![0];
    expect(made).toEqual({
      slug: 'taste',
      title: 'A taste',
      scenes: ['a', 'b'],
      durationSeconds: 2 * sequence[0].durationSeconds,
      routeId: 'c',
    });
  });
});

describe('the text of a scene', () => {
  it('becomes paragraphs that keep their ids while their number stays', () => {
    const [made] = write(
      story([scene('a', END, { text: ' One\nline. \n\n \nTwo.\n', paragraphIds: ['x', 'y'] })])
    ).scenes;
    expect(made.text).toEqual(['One\nline.', 'Two.']);
    expect(made.paragraphIds).toEqual(['x', 'y']);

    const [more] = write(
      story([scene('a', END, { text: 'One.\n\nTwo.\n\nThree.', paragraphIds: ['x', 'y'] })])
    ).scenes;
    expect(more.paragraphIds).toEqual(['p-1', 'p-2', 'p-3']);
  });

  it('requires explicit review of moved paragraph timings and variants without altering metadata', () => {
    const opening = scene('a', END, { choices: [choice('b'), choice('c')] });
    const original = scene('b', END, {
      text: 'A\n\nB',
      paragraphIds: ['one', 'two'],
      paragraphCueSeconds: [0, 2],
      variants: [{ whenChoiceId: 'to-b', text: ['First', 'Second'] }],
    });
    const moved = revisedScene(original, 'B\n\nA');
    const draft = story([opening, moved, scene('c', END)]);
    expect(moved.paragraphIds).toEqual(['two', 'one']);
    expect(moved.paragraphCueSeconds).toEqual([0, 2]);
    expect(moved.variants).toEqual(original.variants);
    expect(texts(draft)).toEqual([expect.stringContaining('review of paragraph times')]);
    expect(write(draft).scenes[1]).not.toHaveProperty('reviewParagraphs');
    moved.reviewParagraphs = undefined;
    expect(texts(draft)).toEqual([]);
  });

  it('does not recycle a deleted bookmark for a simultaneous split', () => {
    const original = scene('a', END, { text: 'Gone\n\nSun rises', paragraphIds: ['gone', 'sun'] });
    const changed = revisedScene(original, 'Sun\n\nrises');
    expect(changed.paragraphIds?.[0]).toBe('sun');
    expect(changed.paragraphIds).not.toContain('gone');
  });

  it('stays long enough to be read, in any script', () => {
    expect(readingSeconds('')).toBe(4);
    expect(readingSeconds('The train was late again. Someone had left a letter.')).toBe(8);
    expect(readingSeconds('列车又晚点了。有人留下了一封信。')).toBeGreaterThan(6);
  });
});
