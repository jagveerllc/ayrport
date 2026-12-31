import type { MediaImage } from '../games/game-media';

import type { Purchase } from '@/shared/titles/buy';

export type PreviewMode = 'challenge' | 'continue' | 'clip' | 'view';

interface Card {
  mode?: PreviewMode | null;
  routeId?: string | null;
  remixCredit?: string | null;
  /** The card is free even when the full title needs a license. */
  purchase?: Purchase | null;
  gameId: string;
  revisionId: string;
  slug: string;
  title: string;
  objective: string;
  durationSeconds: number;
  gameTitle: string;
  gameSlug: string;
  /** Credited creator. */
  author?: string | null;
  cover: MediaImage | null;
  forEveryone?: boolean;
  counts: { plays: number; likes: number; comments: number };
  liked: boolean | null;
  discussionEnabled: boolean;
  achievementId: string | null;
  completed: boolean;
  warmupAllowed?: boolean;
  /** It has mature themes, and the person hasn't confirmed its notice yet: there is nothing else about it. */
  requiresAcknowledgement?: boolean;
  contentNotes?: string | null;
  /** Only on this page: the time to beat in the link that opened the card, in seconds. */
  beat?: number;
  /** Only on this page: the person's own best time since they opened it. */
  best?: number;
  /** Only on this page: the date this is the challenge of. */
  daily?: string;
}

/** An approved, isolated preview of a published artifact. */
export interface GameCard extends Card {
  kind: 'game';
  gameletId: string;
}

export type ExploreCard = GameCard;

export interface ExplorePageResult {
  items: ExploreCard[];
  nextCursor: string | null;
}

/** Every card of the title that this one is from. */
export function cardsUrl({ gameId }: Pick<ExploreCard, 'kind' | 'gameId'>): string {
  return `/api/games/${encodeURIComponent(gameId)}/gamelets`;
}

export const cardId = (card: ExploreCard): string => card.gameletId;

/** Only a challenge is a round of the game: it has sound, can be paused and won, and can start ahead of its card. */
export const isChallenge = (preview: { mode?: PreviewMode | null }): boolean =>
  preview.mode === 'challenge';
