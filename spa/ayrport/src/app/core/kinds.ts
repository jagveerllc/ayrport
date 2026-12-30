import type { PublicationKind } from '@/api/types';

/** The kinds of titles there are, in the order that pages show them, each with the page that lists it. */
export const media: { kind: PublicationKind; path: string; label: string }[] = [
  { kind: 'game', path: 'artifacts', label: $localize`Artifacts` },
];

const KINDS: Record<PublicationKind, string> = {
  game: $localize`Artifact`,
};

/** What one title of a kind is called. */
export const kindName = (kind: PublicationKind): string => KINDS[kind];
