import { formatNumber } from '@jagveerllc/platform/i18n';
import type { PublicationKind } from '@/api/types';

/** What the statistics of a kind call a play, who plays, and what makes one. The API calls it a play for every kind. */
export interface PlayWords {
  /** Above the figures. */
  title: string;
  one: string;
  many: string;
  people: string;
  /** "Time played", where a frame tells how long it was on the screen. */
  time?: string;
  rule: string;
}

const READ = { title: 'Reads', one: 'read', many: 'reads', people: 'readers' };

export const PLAY_WORDS: Record<PublicationKind, PlayWords> = {
  game: {
    title: 'Plays',
    one: 'play',
    many: 'plays',
    people: 'players',
    time: 'Time played',
    rule: 'A play counts when someone starts the published game.',
  },
  story: {
    ...READ,
    time: 'Time read',
    rule: 'A read counts when someone opens the published story.',
  },
  poem: { ...READ, rule: 'A read counts when the published poem was open for three seconds.' },
  image: {
    title: 'Views',
    one: 'view',
    many: 'views',
    people: 'visitors',
    rule: 'A view counts when the published graphic was open for three seconds.',
  },
  track: {
    title: 'Listens',
    one: 'listen',
    many: 'listens',
    people: 'listeners',
    rule: 'A listen counts when someone plays the published track. Its sample doesn’t count.',
  },
};

/** One UTC day of a title's plays. */
export interface PlayDay {
  /** `yyyy-MM-dd`, UTC. */
  day: string;
  plays: number;
  signedInPlays: number;
  players: number;
}

/** `GET /api/workspaces/{id}/games/{gameId}/stats`: the title's plays for its editors. */
export interface GamePlayStats {
  days: number;
  daily: PlayDay[];
  plays: number;
  signedInPlays: number;
  /** Distinct signed-in players over the window. */
  players: number;
  /** Those of them who played on more than one day. */
  returningPlayers: number;
  allTimePlays: number;
  /** How long the window's plays took to become playable, or null when no play reported it. */
  loadTime: LoadTime | null;
  playTime: { plays: number; medianSeconds: number; totalSeconds: number } | null;
  sources: PlayShare[];
  devices: PlayShare[];
  /** The newest first. A deleted build has no version and no date. */
  releases: {
    releaseId: string;
    version: string | null;
    createdAt: string | null;
    plays: number;
    medianSeconds: number | null;
    medianLoadMilliseconds: number | null;
    playsWithErrors: number;
  }[];
  errors: {
    releaseId: string;
    type: string;
    file: string;
    line: number;
    column: number;
    plays: number;
    lastDay: string;
  }[];
}

/** The plays that share a source or a device. The name is null where the player's page didn't say. */
export interface PlayShare {
  name: string | null;
  plays: number;
}

/** Load times over the window, from the player starting the game to the game calling `Ayrport.game.ready()`. */
export interface LoadTime {
  /** The plays that reported one. */
  plays: number;
  medianMilliseconds: number;
  /** The 90th percentile: one play in ten took longer. */
  slowestTenthMilliseconds: number;
}

/** A count in full under 10,000, compact above (12.9K). */
export function formatCount(n: number): string {
  return formatNumber(
    n,
    n < 10_000 ? undefined : { notation: 'compact', maximumFractionDigits: 1 }
  );
}

/**
 * A time as "810 ms", "2.4 s", "14 s", "1 min 30 s" or "2 h 5 min": a time under a second is rounded to tens of
 * milliseconds and longer ones to tenths of seconds, then whole seconds and minutes.
 */
export function formatDuration(milliseconds: number): string {
  const ms = Math.max(0, Math.round(milliseconds));
  if (ms < 995) return `${Math.round(ms / 10) * 10} ms`;
  if (ms < 9_950) return `${(Math.round(ms / 100) / 10).toFixed(1)} s`;
  const seconds = Math.round(ms / 1000);
  if (seconds < 60) return `${seconds} s`;
  const [minutes, rest] = [Math.floor(seconds / 60), seconds % 60];
  if (minutes < 60) return `${minutes} min${rest ? ` ${rest} s` : ''}`;
  return `${formatCount(Math.floor(minutes / 60))} h${minutes % 60 ? ` ${minutes % 60} min` : ''}`;
}
