import type { Purchase } from '@/shared/titles/buy';
import type { MediaImage } from '../works/work-media';
import type { WorkAccessibility, WorkContent, WorkCreator } from '../works/work-view';

/** `challenge` has a goal and can be won. `excerpt` is a part to read, watch or hear. */
export type PreviewMode = 'challenge' | 'excerpt';

/** A preview of a published work, as its file describes it. */
export interface ExploreCard {
  workId: string;
  /** The key for what was seen and won. */
  previewId: string;
  /** Its id in the work's file. */
  preview: string;
  mode: PreviewMode;
  title: string;
  objective: string;
  /** How long it takes about. */
  seconds: number;
  /** The chapter that goes on where it ends. */
  continueAt?: string | null;
  workTitle: string;
  /** The language of what is from the file: both titles, the objective, the notes. */
  language?: string | null;
  workSlug: string;
  /** Whose page the work is on, for its address. */
  maker?: { handle: string } | null;
  creators?: readonly WorkCreator[];
  content?: WorkContent;
  accessibility?: WorkAccessibility;
  requires?: readonly string[];
  remixCredit?: string | null;
  /** The preview is free even when the whole title has to be bought. */
  purchase?: Purchase | null;
  cover: MediaImage | null;
  forEveryone?: boolean;
  counts: { plays: number; likes: number; comments: number };
  liked: boolean | null;
  discussionEnabled: boolean;
  completed: boolean;
  warmupAllowed?: boolean;
  /** It has mature themes, and the person hasn't said yes to it yet. */
  requiresAcknowledgement?: boolean;
  /** Only on this page: the time to beat in the link that opened the card, in seconds. */
  beat?: number;
  /** Only on this page: the person's own best time since they opened it. */
  best?: number;
  /** Only on this page: the date this is the challenge of. */
  daily?: string;
}

export interface ExplorePageResult {
  items: ExploreCard[];
  nextCursor: string | null;
}

/** Every card of the title that this one is from. */
export function cardsUrl({ workId }: Pick<ExploreCard, 'workId'>): string {
  return `/api/works/${encodeURIComponent(workId)}/previews`;
}

export const cardId = (card: ExploreCard): string => card.previewId;

/** The content notice reads a card like a work's page. */
export const noticeOf = ({ workId, ...card }: ExploreCard) => ({ id: workId, ...card });
