import { HttpClient } from '@angular/common/http';
import { Component, booleanAttribute, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { Instance } from '@/core/instance';
import { type Jam, type JamList, whenOf } from './jam';

/** The way from the start page to the work jam that is on, or comes next. Nothing when there is none. */
@Component({
  selector: 'app-jam-banner',
  imports: [RouterLink],
  host: { class: 'block empty:hidden' },
  template: `
    @if (jam(); as jam) {
      <a
        class="mt-5 flex flex-wrap items-center gap-x-6 gap-y-3 rounded-xl bg-surface-2 px-7 py-5 hover:bg-surface-3 max-sm:p-4"
        [routerLink]="['/jams', jam.id]"
        data-testid="jam-banner"
      >
        <span class="min-w-0 flex-1 basis-60 wrap-anywhere">
          <span class="block text-[0.9375rem] font-semibold">
            <ng-container i18n>Game jam</ng-container>, {{ when(jam) }}
          </span>
          <span class="heavy block text-[2.125rem] max-sm:text-2xl">{{ jam.title }}</span>
          @if (jam.theme) {
            <span class="mt-1.5 line-clamp-2 font-medium text-fg-3" i18n
              >Theme: {{ jam.theme }}</span
            >
          }
        </span>
        <span class="btn shrink-0 bg-(--inverse) text-(--on-inverse) max-sm:hidden" i18n>Open</span>
      </a>
    } @else if (listed() && any()) {
      <a class="link text-sm" routerLink="/jams" i18n>Game jams</a>
    }
  `,
})
export class JamBanner {
  private readonly jams = signal<JamList | null>(null);
  private readonly lists = inject(Instance).lists;
  /** It is known whether there is one. */
  readonly settled = signal(!this.lists);
  /** Links to the list of jams when none is on. */
  readonly listed = input(false, { transform: booleanAttribute });
  protected readonly when = whenOf;
  protected readonly any = computed(() => !!this.jams()?.items.length || !!this.jams()?.canManage);
  /** The one to enter or vote in, else the next to start. The list has the one that starts last first. */
  protected readonly jam = computed(() => {
    const jams = [...(this.jams()?.items ?? [])].reverse();
    return (
      jams.find((jam) => jam.phase === 'open' || jam.phase === 'voting') ??
      jams.find((jam) => jam.phase === 'upcoming')
    );
  });

  constructor() {
    if (!this.lists) return;
    inject(HttpClient)
      .get<JamList>('/api/jams', inlineErrors())
      .pipe(
        takeUntilDestroyed(),
        finalize(() => this.settled.set(true))
      )
      .subscribe({ next: (jams) => this.jams.set(jams), error: () => undefined });
  }
}
