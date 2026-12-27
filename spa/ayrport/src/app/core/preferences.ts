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

/** The orders of Explore, as its address has them. The first one holds until the person decides. */
export const FEED_ORDERS = ['random', 'trending', 'experimental', 'personalized'] as const;
export type FeedOrder = (typeof FEED_ORDERS)[number];
export const FEED_ORDER = oneOf('explore.order', FEED_ORDERS);

/** What Explore shows. The first two are only for someone who is signed in. */
export const SHOW_SEEN = onOff('explore.seen', true);
export const SHOW_WON = onOff('explore.won', true);
export const SHOW_MATURE = onOff('explore.mature', false);
export const ONLY_FOLLOWED = onOff('explore.onlyFollowed', false);

export const EXPLORE_SOUND = onOff('explore.sound', true);

export const STORY_SPEEDS = [0.5, 0.75, 1, 1.25, 1.5, 1.75, 2];
export const STORY_SPEED = oneOf('stories.speed', STORY_SPEEDS, 1);
