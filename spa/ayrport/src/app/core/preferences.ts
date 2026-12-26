import { oneOf, onOff, someOf } from '@jagveerllc/platform/preferences';

// What people decide for themselves in Ayrport, beside what is the same in every app. `/settings/explore` has these.

/** The kinds of titles that somebody took out of their Explore. */
export const HIDDEN_KINDS = someOf('explore.hiddenKinds', [
  'game',
  'story',
  'poem',
  'image',
  'track',
]);

export const EXPLORE_SOUND = onOff('explore.sound', true);

export const STORY_SPEEDS = [0.5, 0.75, 1, 1.25, 1.5, 1.75, 2];
export const STORY_SPEED = oneOf('stories.speed', STORY_SPEEDS, 1);
