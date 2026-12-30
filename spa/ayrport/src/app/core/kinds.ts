import type { PublicationKind } from '@/api/types';

/** The kinds of titles there are, in the order that pages show them, each with the page that lists it. */
export const media: { kind: PublicationKind; path: string; label: string }[] = [
  { kind: 'game', path: 'artifacts', label: $localize`Artifacts` },
  { kind: 'story', path: 'stories', label: $localize`Stories` },
  { kind: 'poem', path: 'poetry', label: $localize`Poetry` },
  { kind: 'image', path: 'graphics', label: $localize`Graphics` },
  { kind: 'track', path: 'music', label: $localize`Music` },
];

const KINDS: Record<PublicationKind, string> = {
  game: $localize`Artifact`,
  story: $localize`Story`,
  poem: $localize`Poem`,
  image: $localize`Graphic`,
  track: $localize`Track`,
};

/** What one title of a kind is called. */
export const kindName = (kind: PublicationKind): string => KINDS[kind];
