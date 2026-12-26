import { formatDate } from '@jagveerllc/platform/i18n';
import type { GameCard } from '../games/game-card';

/** A game jam (`GET /api/jams`): a theme, a time to make a game for it, and a time to vote. */
export interface Jam {
  id: string;
  title: string;
  /** Null until it starts; operators see it before. */
  theme: string | null;
  description: string;
  startsAt: string;
  endsAt: string;
  votingEndsAt: string;
  phase: 'upcoming' | 'open' | 'voting' | 'over';
  entries: number;
}

export interface JamList {
  items: Jam[];
  /** This person runs the jams. */
  canManage: boolean;
}

export interface JamEntry {
  game: GameCard;
  /** Its workspace is one of theirs, so they can't vote for it. */
  mine: boolean;
  voted: boolean;
  /** Null until the voting is over. */
  votes: number | null;
}

/** `GET /api/jams/{id}`. */
export interface JamDetails {
  jam: Jam;
  canManage: boolean;
  entries: JamEntry[];
  /** What this person can enter now, their entries included. */
  enterable: { id: string; title: string; workspaceId: string }[];
  votesLeft: number;
}

/** What is going on in the jam and until when. */
export function whenOf(jam: Jam): string {
  switch (jam.phase) {
    case 'upcoming':
      return $localize`Starts ${formatDate(jam.startsAt, 'monthDayTime')}:date:`;
    case 'open':
      return $localize`Open until ${formatDate(jam.endsAt, 'monthDayTime')}:date:`;
    case 'voting':
      return $localize`Voting until ${formatDate(jam.votingEndsAt, 'monthDayTime')}:date:`;
    case 'over':
      return $localize`Ended ${formatDate(jam.votingEndsAt, 'date')}:date:`;
  }
}

export const entriesOf = (count: number): string =>
  count === 1 ? $localize`1 entry` : $localize`${count}:count: entries`;

export const votesOf = (count: number): string =>
  count === 1 ? $localize`1 vote` : $localize`${count}:count: votes`;
