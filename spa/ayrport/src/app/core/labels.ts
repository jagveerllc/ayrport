import { language } from '@jagveerllc/platform/i18n';

interface Named {
  key: string;
  name: string;
  /** Its name in other languages. */
  names?: Readonly<Record<string, string>> | null;
}

/** One of the things that the operator sorts a kind of title by, as `GET /api/config` sends it. */
export interface ConfiguredLabelType extends Named {
  /** A yes or no, which has no values of its own. */
  boolean: boolean;
  values: readonly Named[];
}

/** A title's labels as the API has them: the value of each type, `{"style":"illustrated","multiplayer":false}`. */
export type TitleLabels = Readonly<Record<string, string | boolean>>;

/** A label as an address has it: `style:illustrated`, shown as "Illustrated". */
export interface Label {
  key: string;
  name: string;
}

export interface LabelType {
  key: string;
  name: string;
  boolean: boolean;
  /** Its labels, in the operator's order. */
  labels: readonly Label[];
}

function typeOf(type: ConfiguredLabelType, language: string): LabelType {
  const nameOf = ({ name, names }: Named): string => names?.[language] ?? name;
  const label = (value: string, name: string): Label => ({ key: `${type.key}:${value}`, name });
  return {
    key: type.key,
    name: nameOf(type),
    boolean: type.boolean,
    labels: type.boolean
      ? [label('true', $localize`Yes`), label('false', $localize`No`)]
      : type.values.map((value) => label(value.key, nameOf(value))),
  };
}

/** The labels of a title from the API, as an address has them. */
export const labelKeys = (labels: TitleLabels | null | undefined): string[] =>
  Object.entries(labels ?? {}).map(([type, value]) => `${type}:${value}`);

/** Labels as the API takes them. */
export const titleLabels = (keys: readonly string[]): TitleLabels =>
  Object.fromEntries(
    keys.map((key) => {
      const [type, value] = key.split(':');
      return [type, value === 'true' || (value === 'false' ? false : value)];
    })
  );

/** What one kind of title is sorted by here. */
export class Labels {
  readonly types: readonly LabelType[];
  /** The first type with values of its own. It stands on the cards and leads the lists. */
  readonly main: LabelType | undefined;

  constructor(configured: readonly ConfiguredLabelType[] = [], shown = language()) {
    this.types = configured.map((type) => typeOf(type, shown));
    this.main = this.types.find((type) => !type.boolean);
  }

  /** Labels as people read them. A yes reads as its type's name, and a no as nothing. */
  named(keys: readonly string[]): Label[] {
    return this.types.flatMap((type) => {
      const labels = type.labels.filter(({ key }) => keys.includes(key));
      return type.boolean
        ? labels
            .filter((label) => label === type.labels[0])
            .map(({ key }) => ({ key, name: type.name }))
        : labels;
    });
  }

  /** What a card says of a title: its label of the main type. */
  brief(labels: TitleLabels | null | undefined): string {
    const keys = labelKeys(labels);
    return this.main?.labels.find(({ key }) => keys.includes(key))?.name ?? '';
  }

  /** One label of each type, in the operator's order, and none that this instance doesn't have. */
  chosen(keys: readonly string[]): string[] {
    return this.types.flatMap(
      (type) => type.labels.find(({ key }) => keys.includes(key))?.key ?? []
    );
  }
}

/** `keys` with this label as the only one of its type, or with none of that type. */
export const withLabel = (keys: readonly string[], type: LabelType, label: string | null) => [
  ...keys.filter((key) => !type.labels.some((other) => other.key === key)),
  ...(label ? [label] : []),
];
