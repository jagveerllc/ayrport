import { describe, expect, it } from 'vitest';
import { testLabels } from './instance.testing';
import { Labels, labelKeys, titleLabels, withLabel } from './labels';

describe('labels', () => {
  const games = new Labels(testLabels.game);
  const stories = new Labels([
    {
      key: 'style',
      name: 'Style',
      boolean: false,
      values: [
        { key: 'illustrated', name: 'Illustrated' },
        { key: 'motion-comic', name: 'Motion comic' },
      ],
    },
    { key: 'participation', name: 'Participation', boolean: true, values: [] },
  ]);

  it('names a title’s labels in the operator’s order, a yes by its type and a no not at all', () => {
    expect(games.named(['multiplayer:true', 'genre:word', 'pace:slow'])).toEqual([
      { key: 'genre:word', name: 'Word' },
      { key: 'multiplayer:true', name: 'Multiplayer' },
    ]);
    expect(games.named(['multiplayer:false'])).toEqual([]);
    expect(games.brief({ multiplayer: true, genre: 'word' })).toBe('Word');
    expect(games.brief({ genre: 'gone' })).toBe('');
    expect(games.brief(undefined)).toBe('');
  });

  it('has a value of each type in the API, and an address’s words in between', () => {
    const labels = { genre: 'word', multiplayer: false };
    expect(labelKeys(labels)).toEqual(['genre:word', 'multiplayer:false']);
    expect(titleLabels(['genre:word', 'multiplayer:false'])).toEqual(labels);
    expect(titleLabels(['multiplayer:true'])).toEqual({ multiplayer: true });
  });

  it('keeps one known label of each type from an address', () => {
    expect(
      stories.chosen(['participation:false', 'style:none', 'style:motion-comic', 'genre:word'])
    ).toEqual(['style:motion-comic', 'participation:false']);
    expect(games.chosen(['genre:word', 'genre:action'])).toEqual(['genre:action']);
    const [style] = stories.types;
    expect(withLabel(['participation:true', 'style:illustrated'], style, null)).toEqual([
      'participation:true',
    ]);
    expect(withLabel(['style:illustrated'], style, 'style:motion-comic')).toEqual([
      'style:motion-comic',
    ]);
  });

  it('sorts by nothing where the operator set no labels', () => {
    const none = new Labels();
    expect(none.main).toBeUndefined();
    expect(none.types).toEqual([]);
    expect(none.brief({ genre: 'word' })).toBe('');
  });

  it('leads with the first type that has values', () => {
    expect(new Labels([...testLabels.game!].reverse()).main?.key).toBe('genre');
  });

  it('reads the names in the person’s language, and the operator’s own where there is none', () => {
    const [genre] = testLabels.game!;
    const [action, ...others] = genre.values;
    const german = new Labels(
      [{ ...genre, values: [{ ...action, names: { de: 'Abenteuer' } }, ...others] }],
      'de'
    );
    expect(german.brief({ genre: 'action' })).toBe('Abenteuer');
  });
});
