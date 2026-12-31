import { Component, computed, input, signal } from '@angular/core';
import { type List, fileIn, textIn, withFile } from './contents';
import { LicenseField, PeopleField } from './fields';
import { KeptMedia } from './kept-media';
import { BY_AI, PARTLY_BY_AI } from './made';
import { mediaKind } from './media-type';
import { SOURCE } from './project';
import type { ProjectSession } from './project-session';

/** How a picture or a sound was made, in the words of the IPTC (LIST-13). */
const MADE = [
  ['', 'Not stated'],
  ['digitalCreation', 'A person made it on a computer'],
  ['digitalCapture', 'It is a photo or a recording'],
  [PARTLY_BY_AI, 'Parts of it are from AI'],
  [BY_AI, 'AI made it'],
] as const;

const isByAi = (made: string) => made === BY_AI || made === PARTLY_BY_AI;

/** What the file says about each of its pictures, sounds and videos. */
@Component({
  selector: 'app-media-form',
  imports: [KeptMedia, LicenseField, PeopleField],
  template: `
    @if (files().length) {
      <section
        id="pictures"
        tabindex="-1"
        class="card scroll-mt-24"
        aria-label="Pictures and sounds"
      >
        <h2 class="section-title">Pictures and sounds</h2>
        <p class="mt-1 text-sm text-fg-2">
          @if (missing(); as count) {
            {{ count === 1 ? 'One of them has' : count + ' of them have' }} no description yet.
            People who don’t see or hear need one.
          } @else {
            All of them have a description.
          }
        </p>
        <ul class="mt-4 grid gap-2">
          @for (file of files(); track file.path) {
            <li class="box">
              <details (toggle)="toggle(file.path, $any($event.target).open)">
                <summary class="flex cursor-pointer flex-wrap items-center gap-2 p-3 text-sm">
                  <span class="min-w-0 flex-1 wrap-anywhere text-fg">{{ file.path }}</span>
                  <span class="text-fg-3">{{ file.said ? '' : 'No description' }}</span>
                </summary>
                @if (opened().has(file.path)) {
                  <div class="grid gap-4 p-4 pt-1 md:grid-cols-2">
                    @if (file.drawing) {
                      <img
                        [src]="file.drawing"
                        alt=""
                        class="max-h-80 max-w-full rounded-lg object-contain"
                      />
                    } @else {
                      <app-kept-media
                        [path]="file.path"
                        [hash]="file.sha256"
                        [read]="session().read"
                      />
                    }
                    <div class="grid content-start gap-4">
                      <label class="block text-sm font-medium text-fg">
                        {{
                          file.kind === 'image' ? 'What it shows' : 'What there is to hear or see'
                        }}
                        <textarea
                          #about
                          class="textarea mt-2"
                          rows="3"
                          maxlength="1000"
                          [disabled]="locked()"
                          [value]="file.said"
                          (input)="write(file.path, { description: about.value })"
                        ></textarea>
                      </label>
                      @if (file.kind !== 'image') {
                        <label class="block text-sm font-medium text-fg">
                          File with the words that are spoken or sung
                          <select
                            #words
                            class="select mt-2"
                            [disabled]="locked()"
                            (change)="write(file.path, { transcript: words.value })"
                          >
                            <option value="">None</option>
                            @for (path of texts(); track path) {
                              <option
                                [value]="path"
                                [selected]="path === textIn(file.entry, 'transcript')"
                              >
                                {{ path }}
                              </option>
                            }
                          </select>
                        </label>
                      }
                      <label class="block text-sm font-medium text-fg">
                        How it was made
                        <select
                          #made
                          class="select mt-2"
                          [disabled]="locked() || (file.known && file.byAi)"
                          (change)="write(file.path, { digitalSourceType: made.value })"
                        >
                          @for (one of madeFor(file.entry, file.known); track one[0]) {
                            <option
                              [value]="one[0]"
                              [selected]="one[0] === textIn(file.entry, 'digitalSourceType')"
                            >
                              {{ one[1] }}
                            </option>
                          }
                        </select>
                        @if (file.known) {
                          <span class="mt-1 block font-normal text-fg-3">{{
                            file.byAi
                              ? 'Studio knows it, because you asked for it here.'
                              : 'You asked the AI model for it here, so say that.'
                          }}</span>
                        }
                      </label>
                      <app-people-field
                        label="Made by somebody else than the work"
                        [value]="file.entry"
                        [disabled]="locked()"
                        (changed)="write(file.path, { creators: $event })"
                      />
                      <app-license-field
                        label="Its own license"
                        none="The same as the work"
                        [value]="file.entry"
                        [texts]="texts()"
                        [disabled]="locked()"
                        (changed)="write(file.path, { license: $event })"
                      />
                    </div>
                  </div>
                }
              </details>
            </li>
          }
        </ul>
      </section>
    }
  `,
})
export class MediaForm {
  readonly session = input.required<ProjectSession>();
  protected readonly textIn = textIn;
  protected readonly locked = computed(() => this.session().locked());
  private readonly kept = computed(() =>
    (this.session().project()?.files ?? []).filter(({ path }) => !path.startsWith(SOURCE))
  );
  protected readonly texts = computed(() =>
    this.kept()
      .filter((file) => 'text' in file && /\.(?:txt|md|html?|vtt|srt)$/i.test(file.path))
      .map(({ path }) => path)
  );
  protected readonly files = computed(() => {
    const list = this.session().list();
    const cover = textIn(list?.['cover'] as List, 'file');
    // The cover has words of its own.
    return this.kept().flatMap((file) => {
      // A drawing is text. As a data address it is only a picture, which is all that it is on this page.
      const drawing =
        'text' in file && /\.svg$/i.test(file.path)
          ? `data:image/svg+xml,${encodeURIComponent(file.text)}`
          : '';
      const kind = drawing ? 'image' : mediaKind(file.path);
      if (!list || !kind || file.path === cover) return [];
      const entry = fileIn(list, file.path) ?? {};
      return [
        {
          path: file.path,
          sha256: 'sha256' in file ? file.sha256 : '',
          drawing,
          kind,
          entry,
          said: textIn(entry, 'description'),
          known: 'sha256' in file && this.session().asks.made().has(file.sha256),
          byAi: isByAi(textIn(entry, 'digitalSourceType')),
        },
      ];
    });
  });
  protected readonly missing = computed(() => this.files().filter(({ said }) => !said).length);
  /** Only what somebody opens is loaded. */
  protected readonly opened = signal<ReadonlySet<string>>(new Set());

  protected toggle(path: string, open: boolean) {
    if (open) this.opened.update((all) => new Set([...all, path]));
  }
  /** @param known That the AI model made it here. Then only that is left to say. */
  protected madeFor(entry: List, known: boolean): readonly (readonly [string, string])[] {
    const made = textIn(entry, 'digitalSourceType');
    const all = MADE.some(([word]) => word === made) ? MADE : [...MADE, [made, made] as const];
    return known ? all.filter(([word]) => word === made || isByAi(word)) : all;
  }
  protected write(path: string, change: List) {
    this.session().write((list) => withFile(list, path, change));
  }
}
