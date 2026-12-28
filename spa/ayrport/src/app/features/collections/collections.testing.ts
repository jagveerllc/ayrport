import type { Card } from '../works/works';
import type { Collection, CollectionCard } from './collections';

/** A poem inside a collection. */
export const testWork = (id: string, more: Partial<Card> = {}): Card =>
  ({ id, kind: 'poem', title: `Title ${id}`, description: '', ...more }) as Card;

/** A collection as a list has it: everybody's, with a red cover. */
export const testCard = (id: string, more: Partial<CollectionCard> = {}): CollectionCard => ({
  id,
  title: `Collection ${id}`,
  introduction: '',
  visibility: 'public',
  mine: false,
  hidden: false,
  maker: null,
  color: '#d7263d',
  cover: { url: `/covers/${id}/preview`, fullUrl: `/covers/${id}/full`, alt: '', uploaded: true },
  works: 3,
  kinds: ['poem'],
  peek: [],
  ...more,
});

/** One of the person's own collections, private and without a picture. */
export const testCollection = (more: Partial<Collection> = {}): Collection => ({
  id: 'c-1',
  title: 'Sea poems',
  introduction: '',
  visibility: 'private',
  mine: true,
  hidden: false,
  maker: null,
  color: null,
  cover: null,
  revision: 1,
  coverId: null,
  items: [],
  upload: null,
  ...more,
});

export const testItems = (count: number) =>
  Array.from({ length: count }, (_, i) => ({ work: testWork(String(i)), note: '' }));
