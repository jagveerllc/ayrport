import type { PublicArtifact } from '@/core/artifact';
import { type ProfileSummary, profileName } from '@jagveerllc/platform/profiles';
import type { PublicationKind, WorkMetadata, Suitability } from '@/api/types';
import type { TitleLabels } from '@/core/labels';
import type { Purchase } from '@/shared/titles/buy';
import type { GameMedia } from './game-media';
import { formatNumber } from '@jagveerllc/platform/i18n';

/** How the play page frames a game: 16:9, 4:3, 9:16, or all the room the page has. */
export type DisplayMode = 'wide' | 'standard' | 'portrait' | 'fill';

export const DISPLAY_MODES: readonly { key: DisplayMode; label: string }[] = [
  { key: 'wide', label: $localize`Widescreen (16:9)` },
  { key: 'standard', label: $localize`Standard (4:3)` },
  { key: 'portrait', label: $localize`Portrait (9:16)` },
  { key: 'fill', label: $localize`Fill the player` },
];

/** The input devices a publisher can list, in the order pages show them. */
export const INPUT_DEVICES: readonly { key: string; label: string }[] = [
  { key: 'keyboard', label: $localize`Keyboard` },
  { key: 'mouse', label: $localize`Mouse` },
  { key: 'touch', label: $localize`Touch` },
  { key: 'gamepad', label: $localize`Gamepad` },
];

/** The catalog's filter by device; each key is the parameter that asks for it. */
export const DEVICE_FILTERS: readonly { key: 'mobile' | 'controller'; label: string }[] = [
  { key: 'mobile', label: $localize`Works on phones` },
  { key: 'controller', label: $localize`Works with a controller` },
];

/** The options among `keys`, in the list's order; keys this app doesn't know are dropped. */
export function chosenOf<T extends { key: string }>(
  options: readonly T[],
  keys: readonly string[] | null | undefined
): T[] {
  const chosen = new Set(keys ?? []);
  return options.filter((option) => chosen.has(option.key));
}

/**
 * A game as players see it (its live details): a catalog card, or with `controls` the game's page
 * (`GET /api/games/{id}`).
 */
export interface GameCard {
  artifact?: PublicArtifact | null;
  remixCredit?: string | null;
  kind: PublicationKind;
  work?: WorkMetadata | null;
  suitability?: Suitability;
  /** What to know before opening it, as its publisher wrote it. */
  contentNotes?: string;
  /** The publisher's page for tips or a shop (the title's page only). */
  supportUrl?: string | null;
  /** Whether it is chosen for the first page (the title's page, for operators only). */
  featured?: boolean | null;
  /** It has mature themes and this person hasn't chosen to see it: the card holds only its name and its notes. */
  requiresAcknowledgement?: boolean;
  id: string;
  slug: string;
  title: string;
  description: string;
  /** What the operator sorts its kind by (`Labels`): `genre:puzzle`. */
  labels?: TitleLabels;
  /** The publisher's ready images; the catalog sends the logo and the cover only. */
  media?: GameMedia;
  /** What its name stands on, `#rrggbb`. */
  color?: string | null;
  /** Device keys (`INPUT_DEVICES`) the game can be played with. */
  inputDevices?: string[];
  /** The publisher's own words for it (the game's page only). */
  tags?: string[] | null;
  /** Its publisher says it works on a phone. */
  mobileFriendly?: boolean;
  /** It has to be bought first, and this person hasn't: what it costs. Everything about it is here but the title itself. */
  purchase?: Purchase | null;
  /** Optional support, including for people who already have access. */
  tip?: Purchase | null;
  /** Only on its page: when play returns, once its workspace used the month's downloads. */
  playReturnsAt?: string | null;
  displayMode?: DisplayMode;
  /** The person or Team that publishes it. Null for a preview by someone who doesn't see them. */
  maker?: ProfileSummary | null;
  /** When its active release was made (ISO 8601). */
  releasedAt?: string | null;
  /** How to play, as its publisher wrote it (the game's page only). */
  controls?: string | null;
  /** Its plays of all time. */
  plays?: number;
  /** Its signed-in players' likes. */
  likes?: number;
  /** Whether the signed-in player likes it (the game's page only; null when signed out). */
  liked?: boolean | null;
  /** Its active release's version label and notes (the game's page only; null when it has neither). */
  release?: GameReleaseNotes | null;
}

/** Who made it, where a card has no room for `<app-profile-name>` or is itself a link. */
export const makerName = ({ maker }: Pick<GameCard, 'maker'>): string =>
  maker ? profileName(maker) : '';

export const needsNotice = (card: GameCard): boolean => card.requiresAcknowledgement === true;

/** A release's version label and notes: plain text its publisher wrote; notes keep their line breaks. */
export interface GameReleaseNotes {
  version: string | null;
  notes: string | null;
}

/** The catalog's orders (`?sort=`); the first is the default. */
export const CATALOG_SORTS: readonly { key: string; label: string }[] = [
  { key: 'popular', label: $localize`Popular this week` },
  { key: 'new', label: $localize`:new games|:New` },
  { key: 'updated', label: $localize`Recently updated` },
  { key: 'top', label: $localize`Top rated` },
];

/** A count as cards and buttons show it: 12, 1.2K. */
export const formatCount = (count: number): string =>
  formatNumber(count, { notation: 'compact', maximumFractionDigits: 1 });

export const likesOf = (count: number): string =>
  count === 1 ? $localize`1 like` : $localize`${formatCount(count)}:count: likes`;

export const commentsOf = (count: number): string =>
  count === 1 ? $localize`1 comment` : $localize`${formatCount(count)}:count: comments`;
