import { describe, expect, it } from 'vitest';
import { coverColors } from './cover-colors';

/** A picture of these colors, each with its number of pixels. */
const picture = (...parts: [color: string, pixels: number][]) =>
  parts.flatMap(([color, pixels]) =>
    Array.from({ length: pixels }, () => [
      ...[1, 3, 5].map((at) => parseInt(color.slice(at, at + 2), 16)),
      255,
    ]).flat()
  );

/** The strongest of red, green and blue first. */
const order = (color: string) =>
  [0, 1, 2]
    .map((i) => ({ name: 'rgb'[i], value: parseInt(color.slice(1 + 2 * i, 3 + 2 * i), 16) }))
    .sort((a, b) => b.value - a.value)
    .map(({ name }) => name)
    .join('');

describe('coverColors', () => {
  it('takes the hue that most of the picture has, and then the others', () => {
    const colors = coverColors(picture(['#1f4fae', 600], ['#c2561b', 300], ['#808080', 2000]));
    expect(colors).toHaveLength(2);
    expect(colors.map(order)).toEqual(['bgr', 'rgb']);
    for (const color of colors) expect(color).toMatch(/^#[0-9a-f]{6}$/);
  });

  it('makes a dark cover’s color light enough to stand on a black page', () => {
    const [color] = coverColors(picture(['#5a1018', 900], ['#050505', 2000]));
    expect(order(color)[0]).toBe('r');
    expect(parseInt(color.slice(1, 3), 16)).toBeGreaterThan(200);
  });

  it('finds none in a gray picture, in a few stray pixels, or in what can’t be seen', () => {
    expect(coverColors(picture(['#777777', 500], ['#f4f4f4', 500]))).toEqual([]);
    expect(coverColors(picture(['#777777', 3000], ['#1f4fae', 2]))).toEqual([]);
    expect(coverColors(picture(['#1f4fae', 500]).map((c, i) => (i % 4 === 3 ? 0 : c)))).toEqual([]);
    expect(coverColors([])).toEqual([]);
  });
});
