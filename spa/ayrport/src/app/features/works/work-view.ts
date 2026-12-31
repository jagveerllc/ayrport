import { type ProfileSummary, profileName } from '@jagveerllc/platform/profiles';
import type { TitleLabels } from '@/core/labels';
import type { FileCounts } from '@/core/work/words';
import type { Purchase } from '@/shared/titles/buy';
import type { WorkMedia } from './work-media';
import { formatNumber } from '@jagveerllc/platform/i18n';

/** The shape that a work is made for: 16:9, 9:16, or all the room there is. */
export type Layout = 'any' | 'wide' | 'tall';

/** The catalog's filter by device; each key is the parameter that asks for it. */
export const DEVICE_FILTERS: readonly { key: 'touch' | 'controller'; label: string }[] = [
  { key: 'touch', label: $localize`Works on phones` },
  { key: 'controller', label: $localize`Works with a controller` },
];

/** What to know before a work opens, as its file says it. */
export interface WorkContent {
  audience: 'everyone' | 'mature' | 'unknown';
  notes: readonly string[];
}

export interface WorkAccessibility {
  features: readonly string[];
  hazards: readonly string[];
  controls: readonly string[];
  summary?: string;
}

export interface WorkCreator {
  name: string;
  role?: string;
  homepage?: string;
}

/** `text` is the address of its words, when the file has them. */
export interface WorkLicense {
  spdx?: string;
  name?: string;
  text?: string;
}

/** What the maker says about a work in its file, member by member as in the format. Nobody has checked it. */
export interface WorkFile {
  id: string;
  version: string;
  fingerprint: string;
  bytes: number;
  /** Its source is in the file too. */
  source: boolean;
  language: string;
  translations?: Record<string, { title: string; description: string }>;
  creators: readonly WorkCreator[];
  copyright?: string;
  license?: WorkLicense;
  cover: { alt: string };
  date?: string;
  changes?: string;
  homepage?: string;
  basedOn?: readonly {
    title: string;
    creators: readonly WorkCreator[];
    license?: WorkLicense;
    homepage?: string;
  }[];
  content: WorkContent;
  accessibility: WorkAccessibility;
  display?: { layout?: Layout; inputs?: readonly string[]; sound?: string; howTo?: string };
  requires?: readonly string[];
  uses?: readonly string[];
  chapters?: readonly { id: string; title: string }[];
  /** What it says about single files, in numbers: which ones an AI model made, and whose they are when they are somebody else's. */
  files?: {
    byAi?: FileCounts;
    partlyByAi?: FileCounts;
    credits?: readonly {
      files: FileCounts;
      creators?: readonly WorkCreator[];
      copyright?: string;
      license?: WorkLicense;
      /** The addresses that they were taken from. */
      origins?: readonly string[];
    }[];
    /** Credits that aren't here, because there are too many. */
    more?: number;
  };
}

/** Whether a work can use one of these services, as its file says (LIST-11). */
export const uses = (
  file: Pick<WorkFile, 'requires' | 'uses'> | undefined,
  ...services: string[]
): boolean =>
  [file?.requires, file?.uses].some((names) => names?.some((name) => services.includes(name)));

/** Whether anything of a play is kept: in the account, or for a visitor in the browser. */
export const keepsProgress = (file: Parameters<typeof uses>[0]): boolean =>
  uses(file, 'saves', 'scores', 'achievements');

/** A work as players see it: a catalog card, or with `file` the work's page (`GET /api/works/{id}`). */
export interface WorkView {
  id: string;
  /** With its maker's handle, the address of its page. It never changes. */
  slug: string;
  title: string;
  description: string;
  /** The language of its texts. */
  language?: string | null;
  action?: string | null;
  categories?: readonly string[];
  /** Whom the file names, on a card. */
  creators?: readonly string[];
  content?: WorkContent;
  layout?: Layout;
  /** What it can be used with; each of them alone is enough. */
  inputs?: readonly string[];
  /** The maker's own words for it (the work's page only). */
  tags?: readonly string[] | null;
  /** What its name stands on, `#rrggbb`. */
  color?: string | null;
  /** The rest of what the file says (the work's page only). */
  file?: WorkFile;
  /** Whether anybody can open its page, or only its team and whom they invited (the work's page only). */
  public?: boolean;
  /** This person can download it now (the work's page only). */
  download?: boolean;
  /** Whether this person lets the work have their name. Null: nobody asked, or the work has no use for it. */
  showsName?: boolean | null;
  /** The publisher's page for tips or a shop (the title's page only). */
  supportUrl?: string | null;
  /** The original creator's credit, for a remix made here. */
  remixCredit?: string | null;
  /** Whether it is chosen for the first page (the title's page, for operators only). */
  featured?: boolean | null;
  /** It has mature themes, and this person hasn't said yes to it yet. */
  requiresAcknowledgement?: boolean;
  /** What the operator sorts titles by (`Labels`): `genre:puzzle`. */
  labels?: TitleLabels;
  /** The publisher's ready images; the catalog sends the logo and the cover only. */
  media?: WorkMedia;
  /** It has to be bought first, and this person hasn't: what it costs. Everything about it is here but the title itself. */
  purchase?: Purchase | null;
  /** Optional support, including for people who already have access. */
  tip?: Purchase | null;
  /** Only on its page: when play returns, once its workspace used the month's downloads. */
  playReturnsAt?: string | null;
  /** The person or Team that publishes it. Null for a preview by someone who doesn't see them. */
  maker?: ProfileSummary | null;
  /** When its active release was made (ISO 8601). */
  releasedAt?: string | null;
  /** Its plays of all time. */
  plays?: number;
  /** Its signed-in players' likes. */
  likes?: number;
  /** Whether the signed-in player likes it (the work's page only; null when signed out). */
  liked?: boolean | null;
}

/** The address of a work's page: its maker's name and its own. Someone who can't see its maker gets it by its ID. */
export const workPath = ({
  id,
  slug,
  maker,
}: {
  id: string;
  slug?: string;
  maker?: Pick<ProfileSummary, 'handle'> | null;
}) =>
  maker?.handle && slug
    ? `/u/${encodeURIComponent(maker.handle)}/${encodeURIComponent(slug)}`
    : `/artifacts/${encodeURIComponent(id)}`;

/** Whether the maker says that it flashes. That can hurt somebody, so nothing of it runs before a yes (ACC-5). */
export const flashes = (access: Pick<WorkAccessibility, 'hazards'> | undefined): boolean =>
  !!access?.hazards.includes('flashing');

/** Who made it, where a card has no room for `<app-profile-name>` or is itself a link. */
export const makerName = ({ maker }: Pick<WorkView, 'maker'>): string =>
  maker ? profileName(maker) : '';

export const needsNotice = (card: WorkView): boolean => card.requiresAcknowledgement === true;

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
