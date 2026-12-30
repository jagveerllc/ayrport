import { Component, computed, input } from '@angular/core';
import { formatDate } from '@jagveerllc/platform/i18n';
import type { PublicationKind } from '@/api/types';
import {
  formatCount,
  formatDuration,
  type GamePlayStats,
  PLAY_WORDS,
  type PlayShare,
} from './play-stats';

const SOURCES: Record<string, string> = {
  here: 'Other pages here',
  explore: 'Explore',
  embed: 'Your card on another site',
  link: 'A link or a bookmark',
};

const DEVICES: Record<string, string> = {
  phone: 'Phones',
  tablet: 'Tablets',
  computer: 'Computers',
};

const NONE = '–';

interface Share {
  name: string;
  plays: number;
  percent: number;
}

/** What stands behind a title's plays: how people came, their devices, how each version did, and where a game's scripts failed. */
@Component({
  selector: 'app-studio-play-details',
  template: `
    <div class="mt-5 grid gap-6 border-t border-line pt-4 sm:grid-cols-2">
      @for (group of groups(); track group.title) {
        <div [attr.data-testid]="group.id">
          <h3 class="text-sm font-medium text-fg">{{ group.title }}</h3>
          <ul class="mt-2 space-y-2">
            @for (share of group.shares; track share.name) {
              <li>
                <div class="flex justify-between gap-3 text-sm">
                  <span class="min-w-0 text-fg-2 wrap-anywhere">{{ share.name }}</span>
                  <span class="shrink-0 text-fg-2">
                    {{ count(share.plays) }}
                    <span class="text-fg-3">({{ share.percent }}%)</span>
                  </span>
                </div>
                <div class="mt-1 h-1 rounded-full bg-surface-3" aria-hidden="true">
                  <div
                    class="h-1 rounded-full bg-accent forced-colors:bg-[Highlight]"
                    [style.width.%]="share.percent"
                  ></div>
                </div>
              </li>
            }
          </ul>
        </div>
      }
    </div>

    <div class="mt-5 border-t border-line pt-4" data-testid="plays-builds">
      <h3 id="plays-builds-title" class="text-sm font-medium text-fg">Versions</h3>
      <div
        class="mt-2 overflow-x-auto"
        role="region"
        aria-labelledby="plays-builds-title"
        tabindex="0"
      >
        <table class="w-full text-left text-sm">
          <thead class="text-xs text-fg-3">
            <tr>
              <th scope="col" class="py-1 pr-4 font-normal">Version</th>
              <th scope="col" class="py-1 pr-4 font-normal">{{ words().title }}</th>
              @if (words().time; as time) {
                <th scope="col" class="py-1 pr-4 font-normal">{{ time }}</th>
              }
              @if (kind() === 'game') {
                <th scope="col" class="py-1 pr-4 font-normal">Load time</th>
                <th scope="col" class="py-1 font-normal">Plays with errors</th>
              }
            </tr>
          </thead>
          <tbody class="text-fg-2">
            @for (build of stats().releases; track build.releaseId) {
              <tr class="border-t border-line">
                <th scope="row" class="py-2 pr-4 font-normal text-fg">
                  {{ name(build.releaseId) }}
                </th>
                <td class="py-2 pr-4">{{ count(build.plays) }}</td>
                @if (words().time) {
                  <td class="py-2 pr-4">{{ seconds(build.medianSeconds) }}</td>
                }
                @if (kind() === 'game') {
                  <td class="py-2 pr-4">{{ milliseconds(build.medianLoadMilliseconds) }}</td>
                  <td class="py-2">{{ count(build.playsWithErrors) }}</td>
                }
              </tr>
            }
          </tbody>
        </table>
      </div>
      @if (words().time) {
        <p class="mt-2 text-xs text-fg-3">
          Times are medians: half of the {{ words().many }} were longer.
        </p>
      }
    </div>

    @if (kind() === 'game' && stats().errors.length) {
      <div class="mt-5 border-t border-line pt-4" data-testid="plays-errors">
        <h3 class="text-sm font-medium text-fg">Script errors</h3>
        <ul class="mt-2 space-y-2">
          @for (error of stats().errors; track $index) {
            <li class="flex flex-wrap justify-between gap-x-4 text-sm">
              <span class="min-w-0 text-fg-2 wrap-anywhere">
                <span class="text-fg">{{ error.type }}</span> in
                <code
                  >{{ error.file
                  }}{{ error.line ? ':' + error.line + ':' + error.column : '' }}</code
                >
              </span>
              <span class="text-xs text-fg-3">
                {{ name(error.releaseId) }} · {{ count(error.plays) }}
                {{ error.plays === 1 ? 'play' : 'plays' }}
              </span>
            </li>
          }
        </ul>
        <p class="mt-2 text-xs text-fg-3">
          The place in your files as <code>file:line:column</code>, for games with the current game
          SDK. The text of an error is never sent, because it can contain what a player typed.
        </p>
      </div>
    }
  `,
})
export class StudioPlayDetails {
  readonly stats = input.required<GamePlayStats>();
  readonly kind = input.required<PublicationKind>();

  protected readonly count = formatCount;
  protected readonly words = computed(() => PLAY_WORDS[this.kind()]);

  protected readonly groups = computed(() => [
    {
      id: 'plays-sources',
      title: `Where ${this.words().people} came from`,
      shares: this.shares(this.stats().sources, SOURCES),
    },
    {
      id: 'plays-devices',
      title: 'Their devices',
      shares: this.shares(this.stats().devices, DEVICES),
    },
  ]);

  private readonly names = computed(
    () =>
      new Map(
        this.stats().releases.map((build) => [
          build.releaseId,
          build.version ??
            (build.createdAt ? `Version of ${formatDate(build.createdAt, 'monthDay')}` : ''),
        ])
      )
  );

  protected name(releaseId: string): string {
    return this.names().get(releaseId) || 'A deleted version';
  }

  protected seconds(value: number | null): string {
    return value === null ? NONE : formatDuration(value * 1000);
  }

  protected milliseconds(value: number | null): string {
    return value === null ? NONE : formatDuration(value);
  }

  private shares(shares: readonly PlayShare[], names: Record<string, string>): Share[] {
    const total = shares.reduce((sum, share) => sum + share.plays, 0);
    return shares.map(({ name, plays }) => ({
      name: name === null ? 'Not known' : (names[name] ?? name),
      plays,
      percent: Math.round((plays / total) * 100),
    }));
  }
}
