import type { ParamMap } from '@angular/router';

/** Public metadata of the active release. An action names a button, never an access rule. */
export interface PublicArtifact {
  action: 'explore' | 'play' | 'read' | 'watch' | 'listen' | 'view';
  categories: readonly string[];
}

const actions: Record<PublicArtifact['action'], string> = {
  explore: $localize`Explore`,
  play: $localize`Play`,
  read: $localize`Read`,
  watch: $localize`Watch`,
  listen: $localize`Listen`,
  view: $localize`View`,
};

export const actionLabel = (profile?: PublicArtifact | null) =>
  profile && Object.hasOwn(actions, profile.action) ? actions[profile.action] : $localize`Open`;

export function artifactSlug(raw: string | null): string | null {
  return raw && raw.length <= 64 && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(raw) ? raw : null;
}

const NAMES: Record<string, string> = {
  game: $localize`Game`,
  story: $localize`Story`,
  music: $localize`Music`,
  illustration: $localize`Illustration`,
  animation: $localize`Animation`,
  poem: $localize`Poem`,
  film: $localize`Film`,
};

/** The categories that the list always offers. A creator may use others too. */
export const CATEGORIES: readonly string[] = Object.keys(NAMES);

export const categoryName = (slug: string) =>
  Object.hasOwn(NAMES, slug)
    ? NAMES[slug]
    : slug.charAt(0).toUpperCase() + slug.slice(1).replaceAll('-', ' ');

export const artifactLine = (profile: PublicArtifact, label?: string) =>
  [actionLabel(profile), ...profile.categories.slice(0, 2).map(categoryName), label]
    .filter(Boolean)
    .join(' · ');

// Continue sends an immutable preview reference. Only the server chooses its route.
const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i;
export function continuationOf(query: ParamMap) {
  const slot = query.get('slot');
  const revision = query.get('revision');
  return slot && revision && uuid.test(slot) && uuid.test(revision) ? { slot, revision } : null;
}
