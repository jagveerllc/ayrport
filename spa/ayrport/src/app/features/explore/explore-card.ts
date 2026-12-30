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
  entry?: 'project' | 'excerpt' | null;
  slug: string;
  title: string;
  objective: string;
  durationSeconds: number;
  gameTitle: string;
  gameSlug: string;
  /** Whom a poem, graphic or track names itself. */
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

/** A challenge from a game. */
export interface GameCard extends Card {
  kind: 'game';
  gameletId: string;
}

/** A scene from a story. */
export interface StoryCard extends Card {
  kind: 'story';
  gameletId: string;
}

/** A poem, graphic or track itself. */
export interface WorkCard extends Card {
  kind: 'poem' | 'image' | 'track';
  gameletId: null;
}

export type ExploreCard = GameCard | StoryCard | WorkCard;

export interface ExplorePageResult {
  items: ExploreCard[];
  nextCursor: string | null;
}

/** Every card of the title that this one is from. */
export function cardsUrl({ kind, gameId }: Pick<ExploreCard, 'kind' | 'gameId'>): string {
  const [list, cards] =
    kind === 'game'
      ? ['games', 'gamelets']
      : kind === 'story'
        ? ['stories', 'excerpts']
        : ['works', 'cards'];
  return `/api/${list}/${encodeURIComponent(gameId)}/${cards}`;
}

/** What tells two cards apart: a title can have several scenes, and is itself only one. */
export const cardId = (card: ExploreCard): string => card.gameletId ?? card.gameId;

export const isGame = (card: ExploreCard): card is GameCard => card.kind === 'game';
export const isWork = (card: ExploreCard): card is WorkCard => card.gameletId === null;
