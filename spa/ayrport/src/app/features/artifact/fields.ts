import { Component, computed, input, linkedSignal, output } from '@angular/core';
import { wordFor } from '@/core/work/words';
import { type List, listIn, listsIn, textIn, withMembers } from './contents';

let ids = 0;
/** A label's `for` needs an id of its own, however many of a field there are. */
export const fieldId = () => `field-${++ids}`;

/** Lines that somebody writes one below the other, for a list of the file. */
@Component({
  selector: 'app-lines',
  host: { class: 'block' },
  template: `
    <label class="block text-sm font-medium text-fg" [for]="id">{{ label() }}</label>
    <textarea
      #box
      class="textarea mt-2"
      rows="3"
      [id]="id"
      [value]="text()"
      [disabled]="disabled()"
      [attr.aria-describedby]="help() ? id + '-help' : null"
      (input)="write(box.value)"
    ></textarea>
    @if (help()) {
      <p class="mt-1 text-xs text-fg-3" [id]="id + '-help'">{{ help() }}</p>
    }
  `,
})
export class LinesField {
  readonly label = input.required<string>();
  readonly help = input('');
  readonly value = input.required<readonly string[]>();
  readonly disabled = input(false);
  readonly changed = output<string[]>();
  protected readonly id = fieldId();
  // An empty line says nothing yet. It stays in the box, so that somebody can go on in it.
  protected readonly text = linkedSignal<readonly string[], string>({
    source: this.value,
    computation: (value, before) =>
      before && linesOf(before.value).join('\n') === value.join('\n')
        ? before.value
        : value.join('\n'),
  });
  protected write(text: string) {
    this.text.set(text);
    this.changed.emit(linesOf(text));
  }
}
const linesOf = (text: string) => [
  ...new Set(
    text
      .split('\n')
      .map((line) => line.trim())
      .filter(Boolean)
  ),
];

/** Words of the format that somebody ticks. `none` and `unknown` stand alone (ACC-1). */
@Component({
  selector: 'app-word-choice',
  host: { class: 'block' },
  template: `
    <fieldset [disabled]="disabled()">
      <legend class="text-sm font-medium text-fg">{{ label() }}</legend>
      @if (help()) {
        <p class="mt-1 text-xs text-fg-3">{{ help() }}</p>
      }
      <div class="mt-2 grid gap-x-6 gap-y-2 sm:grid-cols-2">
        @for (word of all(); track word) {
          <label class="flex items-start gap-2 text-sm text-fg-2">
            <input
              #box
              type="checkbox"
              class="mt-0.5"
              [checked]="value().includes(word)"
              (change)="tick(word, box.checked)"
            />
            {{ wordFor(word) }}
          </label>
        }
      </div>
    </fieldset>
  `,
})
export class WordChoice {
  readonly label = input.required<string>();
  readonly help = input('');
  readonly words = input.required<readonly string[]>();
  readonly value = input.required<readonly string[]>();
  readonly disabled = input(false);
  readonly changed = output<string[]>();
  protected readonly wordFor = wordFor;
  /** Also words of the file that aren't offered here. */
  protected readonly all = computed(() => [
    ...this.words(),
    ...this.value().filter((word) => word !== 'unknown' && !this.words().includes(word)),
  ]);

  protected tick(word: string, on: boolean) {
    const others = this.value().filter((one) => one !== word && one !== 'unknown');
    if (!on) this.changed.emit(others);
    else
      this.changed.emit(word === 'none' ? [word] : [...others.filter((o) => o !== 'none'), word]);
  }
}

/** Who made something: the work, one of its files, or what it was made from. */
@Component({
  selector: 'app-people-field',
  host: { class: 'block' },
  template: `
    <fieldset [disabled]="disabled()">
      <legend class="text-sm font-medium text-fg">{{ label() }}</legend>
      @for (one of people(); track $index) {
        @let place = $index;
        <div class="mt-2 grid gap-2 sm:grid-cols-[1fr_1fr_1fr_auto]">
          <input
            #name
            class="input"
            maxlength="200"
            placeholder="Name"
            [attr.aria-label]="'Name ' + (place + 1)"
            [value]="textIn(one, 'name')"
            (input)="write(place, { name: name.value })"
          />
          <input
            #role
            class="input"
            maxlength="100"
            placeholder="What they did"
            [attr.aria-label]="'What they did ' + (place + 1)"
            [value]="textIn(one, 'role')"
            (input)="write(place, { role: role.value })"
          />
          <input
            #page
            class="input"
            type="url"
            maxlength="2000"
            placeholder="https://"
            [attr.aria-label]="'Their page ' + (place + 1)"
            [value]="textIn(one, 'homepage')"
            (input)="write(place, { homepage: page.value })"
          />
          <button
            type="button"
            class="btn btn-ghost btn-sm self-center"
            [attr.aria-label]="'Remove ' + (textIn(one, 'name') || 'name ' + (place + 1))"
            (click)="remove(place)"
          >
            Remove
          </button>
        </div>
      }
      <button type="button" class="btn btn-secondary btn-sm mt-2" (click)="add()">
        Add a name
      </button>
    </fieldset>
  `,
})
export class PeopleField {
  readonly label = input.required<string>();
  readonly value = input.required<List>();
  readonly disabled = input(false);
  /** The list `creators` with the change. */
  readonly changed = output<List[]>();
  protected readonly people = computed(() => listsIn(this.value(), 'creators'));
  protected readonly textIn = textIn;
  protected write(at: number, change: List) {
    this.changed.emit(this.people().map((one, i) => (i === at ? withMembers(one, change) : one)));
  }
  protected add() {
    this.changed.emit([...this.people(), { name: '' }]);
  }
  protected remove(at: number) {
    this.changed.emit(this.people().filter((_, i) => i !== at));
  }
}

const LICENSES = {
  'CC-BY-4.0': 'Creative Commons: share and change it, with credit',
  'CC-BY-SA-4.0': 'Creative Commons: the same, and changes stay as open',
  'CC-BY-NC-4.0': 'Creative Commons: the same, but not for business',
  'CC-BY-NC-ND-4.0': 'Creative Commons: share it unchanged, not for business',
  'CC0-1.0': 'Creative Commons Zero: do anything',
  'Apache-2.0': 'Apache License 2.0, for code',
  MIT: 'MIT License, for code',
  'GPL-3.0-or-later': 'GNU GPL 3 or later, for code',
};
const OTHER = 'other';
const OWN = 'own';

/** What others may do with it. Nothing chosen is a statement too: it is there to keep and to play (LIST-10). */
@Component({
  selector: 'app-license-field',
  host: { class: 'block' },
  template: `
    <label class="block text-sm font-medium text-fg" [for]="id">{{ label() }}</label>
    <select
      #kind
      class="select mt-2"
      [id]="id"
      [disabled]="disabled()"
      [value]="chosen()"
      (change)="choose(kind.value)"
    >
      <option value="">{{ none() }}</option>
      @for (license of licenses; track license[0]) {
        <option [value]="license[0]" [selected]="chosen() === license[0]">
          {{ license[1] }} ({{ license[0] }})
        </option>
      }
      <option [value]="other" [selected]="chosen() === other">Another one of the SPDX list</option>
      <option [value]="own" [selected]="chosen() === own">
        One of its own, with its text in a file
      </option>
    </select>
    @if (chosen() === other) {
      <input
        #spdx
        class="input mt-2"
        maxlength="200"
        placeholder="MPL-2.0"
        aria-label="SPDX license expression"
        [disabled]="disabled()"
        [value]="textIn(license(), 'spdx')"
        (input)="write({ spdx: spdx.value })"
      />
    } @else if (chosen() === own) {
      <div class="mt-2 grid gap-2 sm:grid-cols-2">
        <input
          #name
          class="input"
          maxlength="200"
          placeholder="Name of the license"
          aria-label="Name of the license"
          [disabled]="disabled()"
          [value]="textIn(license(), 'name')"
          (input)="write({ name: name.value, file: textIn(license(), 'file') })"
        />
        <select
          #file
          class="select"
          aria-label="File with its text"
          [disabled]="disabled()"
          (change)="write({ name: textIn(license(), 'name'), file: file.value })"
        >
          <option value="">Choose the file</option>
          @for (path of texts(); track path) {
            <option [value]="path" [selected]="path === textIn(license(), 'file')">
              {{ path }}
            </option>
          }
        </select>
      </div>
    }
  `,
})
export class LicenseField {
  readonly label = input('License');
  /** What it means to choose none. */
  readonly none = input('None: people keep it and play it');
  /** What has a `license`. */
  readonly value = input.required<List>();
  /** The files that can have the text of a license. */
  readonly texts = input.required<readonly string[]>();
  readonly disabled = input(false);
  /** The member `license`, or undefined for none. */
  readonly changed = output<List | undefined>();
  protected readonly id = fieldId();
  protected readonly licenses = Object.entries(LICENSES);
  protected readonly other = OTHER;
  protected readonly own = OWN;
  protected readonly textIn = textIn;
  protected readonly license = computed(() => listIn(this.value(), 'license'));
  protected readonly chosen = computed(() => {
    const license = this.value()['license'];
    if (!license) return '';
    const spdx = textIn(this.license(), 'spdx');
    return spdx in LICENSES ? spdx : 'spdx' in this.license() ? OTHER : OWN;
  });
  protected choose(kind: string) {
    this.changed.emit(
      kind === OWN
        ? { name: '', file: '' }
        : kind === OTHER
          ? { spdx: '' }
          : kind
            ? { spdx: kind }
            : undefined
    );
  }
  protected write(license: List) {
    this.changed.emit(license);
  }
}
