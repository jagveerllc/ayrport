import type { MediaImage } from '../works/work-media';

import type { Purchase } from '@/shared/titles/buy';

export type PreviewMode = 'challenge' | 'continue' | 'clip' | 'view';

interface Card {
  mode?: PreviewMode | null;
  routeId?: string | null;
  remixCredit?: string | null;
  /** The card is free even when the full title needs a license. */
  purchase?: Purchase | null;
  workId: string;
  revisionId: string;
  slug: string;
  title: string;
  objective: string;
  durationSeconds: number;
  workTitle: string;
  workSlug: string;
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
export interface PreviewCard extends Card {
  previewId: string;
}

export type ExploreCard = PreviewCard;

export interface ExplorePageResult {
  items: ExploreCard[];
  nextCursor: string | null;
}

/** Every card of the title that this one is from. */
export function cardsUrl({ workId }: Pick<ExploreCard, 'workId'>): string {
  return `/api/works/${encodeURIComponent(workId)}/previews`;
}

export const cardId = (card: ExploreCard): string => card.previewId;

/** Only a challenge is a round of the work: it has sound, can be paused and won, and can start ahead of its card. */
export const isChallenge = (preview: { mode?: PreviewMode | null }): boolean =>
  preview.mode === 'challenge';
