import type { Provider } from '@angular/core';
import type { PublicationKind } from '@/api/types';
import { type TestSettings, testConfig } from '@jagveerllc/platform/testing';
import { APP_CONFIG, type Settings } from './instance';
import type { ConfiguredLabelType } from './labels';

/** What a test changes: the kinds that are open for everything, and the rest of the configuration. */
export type TestInstance = Omit<TestSettings, 'settings'> & {
  kinds?: PublicationKind[];
  catalog?: Partial<Settings['catalog']>;
  labels?: Settings['catalog']['labels'];
  storyExcerpts?: boolean;
  gameLibraries?: string[];
  projectsEnabled?: boolean;
  artifactStudioEnabled?: boolean;
  remixesEnabled?: boolean;
  studioMediaEnabled?: boolean;
};

/** For `customization`: Studio takes what was made elsewhere, and has no tools to make it. */
export const withoutAuthoring = { features: { authoring: false } };

const values = (...names: string[]) =>
  names.map((name) => ({ key: name.toLowerCase().replaceAll(' ', '-'), name }));

/** A type of label for a test: its values by their names, or none for a yes or no. */
const labelType = (name: string, names: string[] = []): ConfiguredLabelType => ({
  ...values(name)[0],
  boolean: !names.length,
  values: values(...names),
});

/** Labels for three kinds: a type with values, and a yes or no. */
export const testLabels: Settings['catalog']['labels'] = {
  game: [
    labelType('Genre', ['Action', 'Arcade', 'Puzzle', 'Racing', 'Sports', 'Word']),
    labelType('Multiplayer'),
  ],
  story: [labelType('Style', ['Illustrated', 'Motion comic']), labelType('Participation')],
  poem: [labelType('Form', ['Free verse', 'Haiku']), labelType('Rhymes')],
};

/** An instance with games and nothing else, and no labels, unless the test says so. */
export function provideTestInstance(options: TestInstance = {}): Provider {
  const {
    kinds = ['game'],
    catalog,
    labels = {},
    storyExcerpts = false,
    studioMediaEnabled = false,
    projectsEnabled = false,
    artifactStudioEnabled = false,
    remixesEnabled = false,
    gameLibraries = [],
    ...config
  } = options;
  const settings: Settings = {
    catalog: {
      enabledKinds: kinds,
      readable: kinds,
      discoverable: kinds,
      publishable: kinds,
      labels,
      ...catalog,
    },
    storyExcerpts,
    projectsEnabled,
    artifactStudioEnabled,
    remixesEnabled,
    studioMediaEnabled,
    gameLibraries,
  };
  return {
    provide: APP_CONFIG,
    useValue: testConfig({
      ...config,
      customization: {
        ...config.customization,
        instance: { id: 'ayrport', productId: 'ayrport', ...config.customization?.instance },
      },
      settings,
    }),
  };
}
