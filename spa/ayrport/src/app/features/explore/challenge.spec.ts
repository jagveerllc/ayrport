import { describe, expect, it } from 'vitest';
import { beatOf, cardLink, challenge } from './challenge';
import type { GameCard, StoryCard, WorkCard } from './explore-card';

const card = {
  kind: 'game',
  gameId: 'orbit',
  gameletId: 'moon',
  title: 'Moon landing',
  gameTitle: 'Orbit',
} as unknown as GameCard;

describe('Challenge links', () => {
  it('read a time to beat only when a round could take that long', () => {
    expect(['8.4', '12', '600'].map(beatOf)).toEqual([8.4, 12, 600]);
    for (const value of [null, '', '0', '-3', '8.45', '601', '1e2', '٣', '8.4 or lose'])
      expect(beatOf(value)).toBeUndefined();
  });

  it('carry a win, and otherwise only the card', () => {
    expect(challenge({ ...card, best: 8.4 })).toEqual({
      title: 'Moon landing · Orbit',
      text: 'I won “Moon landing” in 8.4 seconds. Can you beat that?',
      url: '/explore?game=orbit&gamelet=moon&beat=8.4',
    });
    // A time that someone else set isn't the person's own.
    expect(challenge({ ...card, beat: 5 })).toEqual({
      title: 'Moon landing · Orbit',
      text: undefined,
      url: '/explore?game=orbit&gamelet=moon',
    });
  });

  it('name the day’s challenge by its game, because the link may be opened on another day', () => {
    const daily = { ...card, daily: '2026-12-22' };
    expect(cardLink(daily)).toBe('/explore?daily=1');
    expect(challenge(daily).url).toBe('/explore?game=orbit&gamelet=moon');
  });

  it('open a story at its scene', () => {
    expect(challenge({ ...card, kind: 'story' } satisfies StoryCard).url).toBe(
      '/explore?story=orbit&excerpt=moon'
    );
  });

  it('come back to a poem’s card, and share its page', () => {
    const poem = {
      ...card,
      kind: 'poem' as const,
      gameletId: null,
      title: 'Tides',
    } satisfies WorkCard;
    expect(cardLink(poem)).toBe('/explore?work=orbit');
    expect(challenge(poem)).toEqual({ title: 'Tides', url: '/poetry/orbit' });
  });
});
