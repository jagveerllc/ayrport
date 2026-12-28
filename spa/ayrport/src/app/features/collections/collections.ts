import { Injectable, inject, signal } from '@angular/core';
import type { ProfileSummary } from '@jagveerllc/platform/profiles';
import type { PublicationKind } from '@/api/types';
import { Saves } from '@/core/saves';
import type { Card } from '@/features/works/works';

/** The most titles in a collection. */
export const MAX_ITEMS = 100;

export type Visibility = 'private' | 'unlisted' | 'public';

export interface Cover {
  url: string;
  /** The same picture, as large as there is. */
  fullUrl: string;
  alt: string;
  /** The owner uploaded it. Otherwise it is the picture of one of the titles. */
  uploaded: boolean;
  /** What the page of that title stands on, `#rrggbb`. */
  color?: string | null;
}

interface Summary {
  id: string;
  title: string;
  introduction: string;
  visibility: Visibility;
  mine: boolean;
  /** A moderator hid it. Only its owner still sees it. */
  hidden: boolean;
  /** Whose it is. */
  maker: ProfileSummary | null;
  /** What its owner puts it on, `#rrggbb`. */
  color: string | null;
  cover: Cover | null;
}

/** A small picture of a title that is inside. */
export interface Peek {
  id: string;
  kind: PublicationKind;
  title: string;
  imageUrl: string;
  color?: string | null;
}

/** What a list shows of a collection. */
export interface CollectionCard extends Summary {
  /** How many titles this person can open in it. */
  works: number;
  /** The kinds of those titles, the most frequent first. */
  kinds: PublicationKind[];
  peek: Peek[];
}

export interface CollectionItem {
  work: Card;
  note: string | null;
}

/** `GET /api/collections/{id}`. */
export interface Collection extends Summary {
  revision: number;
  /** The title whose picture its owner chose for the cover. */
  coverId: string | null;
  items: CollectionItem[];
  /** For its owner: a picture that isn't the cover yet, or can't be. */
  upload: { status: 'Pending' | 'Processing' | 'Ready' | 'Failed'; errorCode?: string } | null;
}

/** `GET /api/collections`. */
export interface CollectionPage {
  items: CollectionCard[];
  nextCursor: string | null;
  /** How many there are on all pages. */
  total: number;
  /** The families of colors that would find something. */
  colors: string[];
}

export const AUDIENCES: { key: Visibility; label: string }[] = [
  { key: 'private', label: $localize`Only me` },
  { key: 'unlisted', label: $localize`Anyone with the link` },
  { key: 'public', label: $localize`Everyone` },
];
export const audienceName = (visibility: Visibility): string =>
  AUDIENCES.find(({ key }) => key === visibility)!.label;

export const titleCount = (count: number): string =>
  count === 1 ? $localize`1 title` : $localize`${count}:count: titles`;

/** What it stands on: its own color, or that of the title whose picture it shows. */
export const colorOf = ({ color, cover }: Pick<Summary, 'color' | 'cover'>): string | null =>
  color ?? cover?.color ?? null;

/** Its pictures need no sign-in. */
export const isOpen = ({ visibility, hidden }: Pick<Summary, 'visibility' | 'hidden'>): boolean =>
  visibility === 'public' && !hidden;

/** What a list shows of a collection that is open. */
export function cardOf(collection: Collection): CollectionCard {
  const { items, revision: _, coverId, upload: __, ...summary } = collection;
  const works = items.map(({ work }) => work);
  return {
    ...summary,
    works: works.length,
    kinds: [...new Set(works.map(({ kind }) => kind))],
    peek: works
      .filter(({ id, coverUrl }) => coverUrl && coverUrl !== summary.cover?.url && id !== coverId)
      .slice(0, 3)
      .map(({ id, kind, title, coverUrl, color }) => ({
        id,
        kind,
        title,
        imageUrl: coverUrl!,
        color,
      })),
  };
}

/** The collections that somebody saved. */
@Injectable({ providedIn: 'root' })
export class SavedCollections extends Saves<CollectionCard> {
  constructor() {
    super(
      'guest-collections',
      '/api/bookmarks/collections',
      '/api/collections/resolve',
      $localize`Saved collections could not be loaded.`
    );
  }
}

/** Tells the pages that show collections when the person changed one of theirs. */
@Injectable({ providedIn: 'root' })
export class CollectionChanges {
  private readonly saved = inject(SavedCollections);
  /** Goes up with each change. A page that waits for the way back sees it once it shows again. */
  readonly count = signal(0);

  tell(id: string): void {
    this.count.update((count) => count + 1);
    if (this.saved.has(id)) void this.saved.refresh();
  }
}
