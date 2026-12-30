import type { Params } from '@angular/router';
import type { PublicationKind, Suitability, WorkMetadata } from '@/api/types';
import type { TitleLabels } from '@/core/labels';
import type { DisplayMode } from '@/features/games/game-card';

/** What the Studio's title page and its cards share. */
export type Audience = 'Private' | 'People' | 'Team' | 'Unlisted' | 'Public';

/** Anyone may open it, with or without an account. */
export const isOpen = (audience: Audience): boolean =>
  audience === 'Public' || audience === 'Unlisted';

export interface StudioGame {
  /** The permanent credit of a community copy, independent of any edited byline. */
  remixCredit?: string | null;
  /** An owner may still withdraw an earlier offer, even if new copies have been paused. */
  hasRemixGrant?: boolean;
  kind: PublicationKind;
  /** Who made it and how. A game has none. */
  work?: WorkMetadata | null;
  id: string;
  stateToken: string;
  workspaceId: string;
  slug: string;
  title: string;
  description: string;
  audience: Audience;
  isPublished: boolean;
  /** It can have a price here. */
  creatorSales?: boolean;
  /** Only people who bought it can open it. */
  paid?: boolean;
  standalonePreviews?: boolean;
  /** In US cents: what a paid title costs, or the tip that a free one asks for. */
  price?: number;
  hasValidatedRelease: boolean;
  /** A moderator hid it: nobody sees it and it can't change. */
  isHidden: boolean;
  metadataRevision: number;
  liveMetadataRevision: number;
  activeReleaseId: string | null;
  /** What the operator sorts its kind by: `genre:puzzle`. */
  labels?: TitleLabels;
  /** How to play, shown on the game's page. */
  controls?: string;
  /** Device keys (`INPUT_DEVICES`) it can be played with. */
  inputDevices?: string[];
  tags?: string[];
  mobileFriendly?: boolean;
  suitability: Suitability;
  contentNotes: string;
  /** The publisher's page for tips or a shop; empty for none. */
  supportUrl: string;
  /** What its page stands on, `#rrggbb`; empty for none. */
  color: string;
  /** How the play page frames the game. */
  displayMode?: DisplayMode;
}

/** A draft is private until it is published, so the audience it offers first is everyone. */
export const audienceOf = ({
  audience,
  isPublished,
}: Pick<StudioGame, 'audience' | 'isPublished'>): Audience =>
  audience === 'Private' && !isPublished ? 'Public' : audience;

/** A save or activation changes the token. Only continue if the reviewed listing still matches. */
export function sameListing(reviewed: StudioGame, current: StudioGame): boolean {
  return (
    current.id === reviewed.id &&
    !current.isHidden &&
    current.isPublished === reviewed.isPublished &&
    current.metadataRevision === reviewed.metadataRevision &&
    current.audience === reviewed.audience &&
    current.displayMode === reviewed.displayMode
  );
}

/** What publishing a title sends: exactly what the page shows. */
export const publishing = (
  game: Pick<
    StudioGame,
    'metadataRevision' | 'liveMetadataRevision' | 'audience' | 'activeReleaseId'
  >
) => ({
  published: true,
  expected: {
    revision: game.metadataRevision,
    liveRevision: game.liveMetadataRevision,
    audience: game.audience,
    activeReleaseId: game.activeReleaseId,
  },
});

/** How the Studio speaks about each kind: what a title is, who opens it and what they do, and where its page is. */
export const WORDS: Record<
  PublicationKind,
  { name: string; people: string; use: string; page: string }
> = {
  game: { name: 'game', people: 'Players', use: 'play', page: '/games' },
  story: { name: 'story', people: 'Readers', use: 'read', page: '/stories' },
  poem: { name: 'poem', people: 'Readers', use: 'read', page: '/poetry' },
  image: { name: 'graphic', people: 'Visitors', use: 'see it', page: '/graphics' },
  track: { name: 'track', people: 'Listeners', use: 'listen', page: '/music' },
};

/** Who can open a title once it is published for this audience. */
export const audienceText = (audience: Audience, kind: PublicationKind): string => {
  const verb = WORDS[kind].use;
  return {
    Private: 'Only workspace editors can preview.',
    People: `Only the people you invite and workspace editors can ${verb}.`,
    Team: `Only team members can ${verb}.`,
    Unlisted: `Anyone with the link can ${verb}. It is in no list and no search.`,
    Public: `Anyone can ${verb}.`,
  }[audience];
};

/** A title as the Studio lists it. */
export type StudioTitle = Pick<
  StudioGame,
  | 'kind'
  | 'id'
  | 'slug'
  | 'title'
  | 'description'
  | 'audience'
  | 'isPublished'
  | 'isHidden'
  | 'hasValidatedRelease'
  | 'paid'
  | 'price'
> & {
  /** It went offline when the workspace's right to publish ended, and can go straight back. */
  canReturn: boolean;
};

/** The Studio's word for what a title is, and the badge's color. A moderator's decision comes before everything else. */
export const studioStatus = ({
  isHidden,
  isPublished,
  canReturn,
}: Pick<StudioTitle, 'isHidden' | 'isPublished' | 'canReturn'>) =>
  isHidden
    ? { name: 'Hidden', look: 'badge-danger' }
    : isPublished
      ? { name: 'Published', look: 'badge-success' }
      : canReturn
        ? { name: 'Offline', look: '' }
        : { name: 'Draft', look: 'badge-info' };

/** What a title of this kind is called in the Studio, which is in English. */
export const studioKind = (kind: PublicationKind): string => WORDS[kind].name;

/** Poems, graphics and music are written in the Studio instead of uploaded as a build. */
export const isNative = (kind: string): boolean =>
  kind === 'poem' || kind === 'image' || kind === 'track';

/** The Studio page of a title. */
export const studioPath = (workspace: string, title: { id: string }): string[] => [
  '/w',
  workspace,
  'games',
  title.id,
];

/** Where an editor tries a version before anyone else gets it. */
export function previewOf(
  { kind, id, activeReleaseId }: Pick<StudioGame, 'kind' | 'id' | 'activeReleaseId'>,
  release: string,
  workspace: string
): { path: string[]; query: Params } {
  const { page } = WORDS[kind];
  if (isNative(kind)) return { path: [page, id], query: { preview: true, releaseId: release } };
  return kind === 'story'
    ? { path: [page, id, 'read'], query: { preview: true, release, workspace } }
    : // The player says so when it isn't the version that people get.
      {
        path: [page, id, 'play'],
        query: { preview: true, ...(release !== activeReleaseId && { release }) },
      };
}

/** The retention notice: what the operator's retention policy will remove, and when. */
export interface GameRetention {
  builds: { reason: 'publishing-ended' | 'hidden'; since: string; removeAt: string } | null;
  releases: { releaseId: string; inactiveSince: string; removeAt: string }[];
}
