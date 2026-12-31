import { Injectable, inject } from '@angular/core';
import { platformConfigToken } from '@jagveerllc/platform/config';
import type { AiModel } from '@jagveerllc/platform/shell';
import { type ConfiguredLabelType, Labels } from './labels';

/** Ayrport's own part of `GET /api/config`. */
export interface Settings {
  /** What people can do here with titles, and what sorts them. */
  catalog: {
    readable: boolean;
    discoverable: boolean;
    publishable: boolean;
    labels: readonly ConfiguredLabelType[];
  };
  /** The page that loads what most works start with, their engine. Null: they have nothing in common. */
  loadAhead: string | null;
  /** The operator accepts editable work projects alongside uploaded builds. */
  projectsEnabled?: boolean;
  artifactStudioEnabled?: boolean;
  managedBuilds?: boolean;
  remixesEnabled?: boolean;
  studioMediaEnabled?: boolean;
  /** Null: the installation has no AI model. The shared list of models reads it. */
  ai?: {
    models: readonly AiModel[];
    /** What the plan of a new idea costs with each model, in US dollars. */
    plan?: readonly { model: string; about: number; most: number }[];
  } | null;
}

export const APP_CONFIG = platformConfigToken<Settings>();

/** What this instance offers, as the pages ask it. The server decides each of these again. */
@Injectable({ providedIn: 'root' })
export class Instance {
  private readonly config = inject(APP_CONFIG);
  private readonly catalog = this.config.settings.catalog;

  /** Names what a browser keeps for this instance only. */
  readonly id = this.config.customization.instance.id;
  /** The catalog lists published titles. */
  readonly lists = this.catalog.discoverable;
  /** A published title can be opened. */
  readonly opens = this.catalog.readable;
  /** New titles and versions are accepted. */
  readonly publishes = this.catalog.publishable;
  /** The page that lists titles, or the front page where none does. */
  readonly listPath = this.lists ? '/artifacts' : '/';
  /** What sorts titles. */
  readonly labels = new Labels(this.catalog.labels);
  readonly studioMediaEnabled = this.config.settings.studioMediaEnabled === true;
  readonly managedBuilds = this.config.settings.managedBuilds === true;
  readonly artifactStudioEnabled = this.config.settings.artifactStudioEnabled === true;
  readonly projectsEnabled = this.config.settings.projectsEnabled === true;
  readonly remixesEnabled = this.config.settings.remixesEnabled === true;
  /** Titles can be made in Studio. Without it, people write or upload what they made elsewhere. */
  readonly authoring = this.has('authoring');
  readonly loadAhead = this.config.settings.loadAhead;
  /** What the plan of a new idea costs with each AI model. Empty: there is none. */
  readonly planPrices = this.config.settings.ai?.plan ?? [];
  readonly canRemix =
    this.remixesEnabled && this.lists && this.opens && this.publishes && this.projectsEnabled;

  /** Without it, only people who have signed in can look at titles. */
  readonly publicAccess = this.has('publicAccess');
  /** The guides. */
  readonly docs =
    this.config.customization.links.find((link) => link.key === 'documentation')?.url ?? null;

  /** Whether one of the instance's features is on. */
  has(feature: string): boolean {
    return this.config.customization.features[feature] !== false;
  }
}
