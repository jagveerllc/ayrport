import { oneOf, onOff } from '@jagveerllc/platform/preferences';

// What people decide for themselves in Ayrport, beside what is the same in every app. `/settings/explore` has these.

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

/** Whether works that are played may have sound. */
export const PLAYER_SOUND = onOff('player.sound', true);
