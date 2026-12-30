import { Injectable, inject } from '@angular/core';
import { platformConfigToken } from '@jagveerllc/platform/config';
import type { PublicationKind } from '@/api/types';
import { media } from './kinds';
import { type ConfiguredLabelType, Labels } from './labels';

type Kinds = readonly PublicationKind[];

/** Ayrport's own part of `GET /api/config`. */
export interface Settings {
  /** What people can do here with each kind of title, and what sorts it. */
  catalog: {
    enabledKinds: Kinds;
    readable: Kinds;
    discoverable: Kinds;
    publishable: Kinds;
    labels: Partial<Record<PublicationKind, readonly ConfiguredLabelType[]>>;
  };
  /** Whether a story's page shows how it starts. */
  storyExcerpts: boolean;
  /** Addresses of public files that most games start with, such as their engine. */
  gameLibraries: readonly string[];
  /** The operator accepts editable game projects alongside uploaded builds. */
  projectsEnabled?: boolean;
  artifactStudioEnabled?: boolean;
  managedBuilds?: boolean;
  remixesEnabled?: boolean;
  studioMediaEnabled?: boolean;
}

export const APP_CONFIG = platformConfigToken<Settings>();

/** What this instance offers, as the pages ask it. The server decides each of these again. */
@Injectable({ providedIn: 'root' })
export class Instance {
  private readonly config = inject(APP_CONFIG);
  private readonly catalog = this.config.settings.catalog;

  /** Names what a browser keeps for this instance only. */
  readonly id = this.config.customization.instance.id;
  /** The kinds its workspaces may work on. */
  readonly kinds = this.catalog.enabledKinds;
  /** The kinds that a new title or a new version can have. */
  readonly publishable = this.catalog.publishable;
  readonly storyExcerpts = this.config.settings.storyExcerpts;
  readonly studioMediaEnabled = this.config.settings.studioMediaEnabled === true;
  readonly managedBuilds = this.config.settings.managedBuilds === true;
  readonly artifactStudioEnabled = this.config.settings.artifactStudioEnabled === true;
  readonly projectsEnabled = this.config.settings.projectsEnabled === true;
  readonly remixesEnabled = this.config.settings.remixesEnabled === true;
  /** Titles can be made in Studio. Without it, people write or upload what they made elsewhere. */
  readonly authoring = this.has('authoring');
  readonly gameLibraries = this.config.settings.gameLibraries;
  private readonly sorted = new Map<PublicationKind, Labels>();
  /** The kinds it lists. */
  readonly listed = media.filter(({ kind }) => this.lists(kind));
  /** The kinds that Explore can show. A story is there with the scenes that its publisher chose. */
  readonly explored = this.listed.filter(({ kind }) => kind !== 'story' || this.storyExcerpts);
  readonly showsStarters = this.explored.some(({ kind }) => this.canRemix(kind));

  canRemix(kind: PublicationKind): boolean {
    return (
      this.remixesEnabled &&
      this.lists(kind) &&
      this.opens(kind) &&
      this.publishes(kind) &&
      (kind === 'poem' ||
        (kind === 'game' && this.projectsEnabled) ||
        (kind === 'story' && this.storyExcerpts))
    );
  }

  /** It lists poems, graphics or music, which people save and collect. */
  readonly listsWorks = this.lists('poem') || this.lists('image') || this.lists('track');
  /** They are not all it lists, so there is one catalog of everything. */
  readonly mixedCatalog = this.listsWorks && this.listed.length > 1;
  /** Without it, only people who have signed in can look at titles. */
  readonly publicAccess = this.has('publicAccess');
  /** The guides. */
  readonly docs =
    this.config.customization.links.find((link) => link.key === 'documentation')?.url ?? null;

  /** Whether one of the instance's features is on. */
  has(feature: string): boolean {
    return this.config.customization.features[feature] !== false;
  }

  /** Whether the catalog lists published titles of this kind. */
  lists(kind: PublicationKind): boolean {
    return this.catalog.discoverable.includes(kind);
  }

  /** The page that lists this kind of title, or the front page where none does. */
  listPath(kind: PublicationKind): string {
    return '/' + (this.listed.find((medium) => medium.kind === kind)?.path ?? '');
  }

  /** What sorts this kind of title. */
  labels(kind: PublicationKind): Labels {
    let labels = this.sorted.get(kind);
    if (!labels) this.sorted.set(kind, (labels = new Labels(this.catalog.labels[kind])));
    return labels;
  }

  /** Whether a published title of this kind can be opened. */
  opens(kind: PublicationKind): boolean {
    return this.catalog.readable.includes(kind);
  }

  /** Whether new versions of this kind of title are accepted. */
  publishes(kind: PublicationKind): boolean {
    return this.publishable.includes(kind);
  }
}
