import { Component, computed, input, resource, signal } from '@angular/core';
import type { Ask, Asks } from './asks';
import { PLAN } from './change';
import { type ShownLine, shownChanges } from './lines';
import { reasonOf } from './reason';

const NAMES = { '+': 'New: ', '−': 'Gone: ', '': '' } as const;

/** The files that a request changed, each with its lines before and after. The texts come when somebody opens one. */
@Component({
  selector: 'app-changed-lines',
  template: `
    @for (file of files(); track file.path) {
      <details
        class="border-b border-line text-sm last:border-0"
        [open]="opened() === file.path"
        (toggle)="toggle(file.path, $event)"
      >
        <summary class="cursor-pointer py-2 wrap-anywhere text-fg-2">
          <span class="font-mono text-xs text-fg">{{ file.path }}</span>
          {{ counted(file) }}
        </summary>
        @if (opened() === file.path) {
          @if (changes.error(); as error) {
            <p class="pb-3 text-danger-fg" role="alert">{{ reasonOf(error) }}</p>
          } @else if (parts(); as shown) {
            <div
              class="mb-3 max-h-96 overflow-auto rounded-lg bg-surface-2 py-2 font-mono text-xs leading-5"
              dir="ltr"
              role="region"
              tabindex="0"
              [attr.aria-label]="'Changes in ' + file.path"
            >
              @for (part of shown; track $index; let last = $last) {
                <div class="w-max min-w-full">
                  @for (line of part; track $index) {
                    <div class="flex px-3 whitespace-pre" [class]="color(line)">
                      <span class="w-10 flex-none pr-2 text-right text-fg-3 select-none">{{
                        line.number
                      }}</span>
                      <span class="w-4 flex-none select-none" aria-hidden="true">{{
                        line.sign
                      }}</span>
                      <span
                        ><span class="sr-only">{{ names[line.sign] }}</span
                        >{{ line.text }}</span
                      >
                    </div>
                  }
                </div>
                @if (!last) {
                  <p class="px-3 text-fg-3" aria-hidden="true">⋯</p>
                }
              }
            </div>
          } @else {
            <p class="pb-3 text-fg-3" role="status">Loading…</p>
          }
        }
      </details>
    }
  `,
})
export class ChangedLines {
  readonly asks = input.required<Asks>();
  readonly ask = input.required<Ask>();

  /** What a plan changes beside itself only repeats it. */
  protected readonly files = computed(() => {
    const { kind, files } = this.ask();
    return kind === 'Plan' ? files.filter(({ path }) => path === PLAN) : files;
  });
  protected readonly reasonOf = reasonOf;
  protected readonly names = NAMES;
  protected readonly opened = signal('');
  protected readonly changes = resource({
    params: () => (this.opened() ? { asks: this.asks(), id: this.ask().id } : undefined),
    loader: ({ params }) => params.asks.changesOf(params.id),
  });
  protected readonly parts = computed(() => {
    const change = this.changes.hasValue()
      ? this.changes.value().find(({ path }) => path === this.opened())
      : undefined;
    return change && shownChanges(change.before ?? '', change.after ?? '');
  });

  protected toggle(path: string, event: Event) {
    const { open } = event.target as HTMLDetailsElement;
    if (open) this.opened.set(path);
    else if (this.opened() === path) this.opened.set('');
  }

  protected counted({ added, removed }: Ask['files'][number]): string {
    const lines = (count: number) => (count === 1 ? '1 line' : `${count} lines`);
    if (!removed) return `${lines(added)} added`;
    return added ? `${lines(added)} added, ${removed} taken out` : `${lines(removed)} taken out`;
  }

  protected color({ sign }: ShownLine): string {
    return sign === '+' ? 'bg-success-fg/15' : sign === '−' ? 'bg-danger-fg/15' : '';
  }
}
