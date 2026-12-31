import type { Params } from '@angular/router';
import type { Suitability } from '@/api/types';
import type { TitleLabels } from '@/core/labels';
import type { DisplayMode } from '@/features/works/work-view';

/** What the Studio's title page and its cards share. */
export type Audience = 'Private' | 'People' | 'Team' | 'Unlisted' | 'Public';

/** Anyone may open it, with or without an account. */
export const isOpen = (audience: Audience): boolean =>
  audience === 'Public' || audience === 'Unlisted';

export interface StudioWork {
  /** The permanent credit of a community copy, independent of any edited byline. */
  remixCredit?: string | null;
  /** An owner may still withdraw an earlier offer, even if new copies have been paused. */
  hasRemixGrant?: boolean;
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
  /** What the operator sorts titles by: `genre:puzzle`. */
  labels?: TitleLabels;
  /** People can keep it as one file. */
  download?: boolean;
  /** How to play, shown on the work's page. */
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
  /** How the play page frames the work. */
  displayMode?: DisplayMode;
}

/** A draft is private until it is published, so the audience it offers first is everyone. */
export const audienceOf = ({
  audience,
  isPublished,
}: Pick<StudioWork, 'audience' | 'isPublished'>): Audience =>
  audience === 'Private' && !isPublished ? 'Public' : audience;

/** A save or activation changes the token. Only continue if the reviewed listing still matches. */
export function sameListing(reviewed: StudioWork, current: StudioWork): boolean {
  return (
    current.id === reviewed.id &&
    !current.isHidden &&
    current.isPublished === reviewed.isPublished &&
    current.metadataRevision === reviewed.metadataRevision &&
    current.audience === reviewed.audience &&
    current.displayMode === reviewed.displayMode
  );
}

/** Name the exact build and listing reviewed for either publication change. */
export const publicationChange = (work: StudioWork, published: boolean) => ({
  published,
  expected: {
    stateToken: work.stateToken,
    revision: work.metadataRevision,
    liveRevision: work.liveMetadataRevision,
    audience: work.audience,
    activeReleaseId: work.activeReleaseId,
  },
});

/** How the Studio, which is in English, speaks about titles: what one is, who opens it and what they do, and where its page is. */
export const WORDS = {
  name: 'artifact',
  people: 'Visitors',
  use: 'open it',
  page: '/artifacts',
};

/** Who can open a title once it is published for this audience. */
export const audienceText = (audience: Audience): string =>
  ({
    Private: 'Only workspace editors can preview.',
    People: `Only the people you invite and workspace editors can ${WORDS.use}.`,
    Team: `Only team members can ${WORDS.use}.`,
    Unlisted: `Anyone with the link can ${WORDS.use}. It is in no list and no search.`,
    Public: `Anyone can ${WORDS.use}.`,
  })[audience];

/** A title as the Studio lists it. */
export type StudioTitle = Pick<
  StudioWork,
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

/** The Studio page of a title. */
export const studioPath = (workspace: string, title: { id: string }): string[] => [
  '/w',
  workspace,
  'works',
  title.id,
];

/** Where an editor tries a version before anyone else gets it. */
export function previewOf(
  { id, activeReleaseId }: Pick<StudioWork, 'id' | 'activeReleaseId'>,
  release: string
): { path: string[]; query: Params } {
  return {
    path: [WORDS.page, id, 'open'],
    query: { preview: true, ...(release !== activeReleaseId && { release }) },
  };
}

/** The retention notice: what the operator's retention policy will remove, and when. */
export interface WorkRetention {
  builds: { reason: 'publishing-ended' | 'hidden'; since: string; removeAt: string } | null;
  releases: { releaseId: string; inactiveSince: string; removeAt: string }[];
}
