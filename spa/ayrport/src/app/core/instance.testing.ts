import type { Provider } from '@angular/core';
import type { AiModel } from '@jagveerllc/platform/shell';
import { type TestSettings, testConfig } from '@jagveerllc/platform/testing';
import { APP_CONFIG, type Settings } from './instance';
import type { ConfiguredLabelType } from './labels';

/** What a test changes: whether there are titles at all, and the rest of the configuration. */
export type TestInstance = Omit<TestSettings, 'settings'> & {
  /** Titles are listed, opened and accepted. */
  titles?: boolean;
  catalog?: Partial<Settings['catalog']>;
  labels?: Settings['catalog']['labels'];
  workLibraries?: string[];
  projectsEnabled?: boolean;
  artifactStudioEnabled?: boolean;
  remixesEnabled?: boolean;
  studioMediaEnabled?: boolean;
  /** The AI models that people can choose. Without any, AI is off. */
  aiModels?: AiModel[];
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

/** A type with values, and a yes or no. */
export const testLabels: Settings['catalog']['labels'] = [
  labelType('Genre', ['Action', 'Arcade', 'Puzzle', 'Racing', 'Sports', 'Word']),
  labelType('Multiplayer'),
];

/** An instance with titles and no labels, unless the test says so. */
export function provideTestInstance(options: TestInstance = {}): Provider {
  const {
    titles = true,
    catalog,
    labels = [],
    studioMediaEnabled = false,
    projectsEnabled = false,
    artifactStudioEnabled = false,
    remixesEnabled = false,
    workLibraries = [],
    aiModels,
    ...config
  } = options;
  const settings: Settings = {
    catalog: {
      readable: titles,
      discoverable: titles,
      publishable: titles,
      labels,
      ...catalog,
    },
    projectsEnabled,
    artifactStudioEnabled,
    remixesEnabled,
    studioMediaEnabled,
    workLibraries,
    ...(aiModels && {
      ai: {
        models: aiModels,
        plan: aiModels.map(({ id }) => ({ model: id, about: 0.02, most: 0.06 })),
      },
    }),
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
