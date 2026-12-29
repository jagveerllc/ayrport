import type { PublicationKind, StoryMetadata, Suitability } from '@/api/types';
import type { TitleLabels } from '@/core/labels';
import type { DisplayMode } from '@/features/games/game-card';

/** What the Studio's title page and its cards share. */
export type Audience = 'Private' | 'People' | 'Team' | 'Unlisted' | 'Public';

/** Anyone may open it, with or without an account. */
export const isOpen = (audience: Audience): boolean =>
  audience === 'Public' || audience === 'Unlisted';

export interface StudioGame {
  kind: PublicationKind;
  story?: StoryMetadata | null;
  id: string;
  stateToken: string;
  workspaceId: string;
  slug: string;
  title: string;
  description: string;
  audience: Audience;
  isPublished: boolean;
  creatorSales?: boolean;
  saleBound?: boolean;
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

/** Who can open a title once it is published for this audience. */
export const audienceText = (audience: Audience, story: boolean): string =>
  ({
    Private: 'Only workspace editors can preview.',
    People: `Only invited ${story ? 'readers' : 'players'} and workspace editors can ${story ? 'read' : 'play'}.`,
    Team: `Only team members can ${story ? 'read' : 'play'}.`,
    Unlisted: `Anyone with the link can ${story ? 'read' : 'play'}. It is in no list and no search.`,
    Public: `Anyone can ${story ? 'read' : 'play'}.`,
  })[audience];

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

/** The Studio uses English display names. The wire kind stays stable for existing titles. */
export const studioKind = (kind: PublicationKind) => (kind === 'image' ? 'graphic' : kind);

/** Poems, graphics and music are written in the Studio instead of uploaded as a build. */
export const isNative = (kind: string): boolean =>
  kind === 'poem' || kind === 'image' || kind === 'track';

/** The Studio page of a title. */
export const studioPath = (workspace: string, title: { id: string; kind: string }): string[] => [
  '/w',
  workspace,
  isNative(title.kind) ? 'works' : 'games',
  title.id,
];

/** The retention notice: what the operator's retention policy will remove, and when. */
export interface GameRetention {
  builds: { reason: 'publishing-ended' | 'hidden'; since: string; removeAt: string } | null;
  releases: { releaseId: string; inactiveSince: string; removeAt: string }[];
}
