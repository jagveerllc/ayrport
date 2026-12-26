import { Component, inject } from '@angular/core';
import { formatNumber } from '@jagveerllc/platform/i18n';
import { SettingSelect, SettingSwitch } from '@jagveerllc/platform/settings';
import type { PublicationKind } from '@/api/types';
import { Instance } from '@/core/instance';
import { EXPLORE_SOUND, STORY_SPEED, STORY_SPEEDS } from '@/core/preferences';
import { FeedKinds } from './feed-kinds';

/** `/settings/explore`: which types of titles Explore shows this person, and how titles play. */
@Component({
  selector: 'app-explore-settings',
  imports: [SettingSelect, SettingSwitch],
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title" i18n>Feed and playback</h1>
          <p class="page-subtitle" i18n>What Explore shows you, and how it plays.</p>
        </div>
      </div>
      <div class="space-y-6">
        @if (kinds.all.length > 1) {
          <section class="card" aria-labelledby="feed-kinds-title" data-testid="feed-kinds">
            <h2 id="feed-kinds-title" class="card-title" i18n>What you see in Explore</h2>
            <p id="feed-kinds-hint" class="mt-1 mb-4 text-sm text-fg-2" i18n>
              Explore mixes every type of title. Turn off what you’d rather not see. One type always
              stays on.
            </p>
            @for (medium of kinds.all; track medium.kind) {
              @let on = kinds.shown().includes(medium.kind);
              <div class="setting setting-inline">
                <label class="text-sm font-medium text-fg" [for]="'feed-' + medium.kind">{{
                  medium.label
                }}</label>
                <input
                  type="checkbox"
                  role="switch"
                  class="switch"
                  [id]="'feed-' + medium.kind"
                  aria-describedby="feed-kinds-hint"
                  [checked]="on"
                  [attr.aria-disabled]="(on && kinds.shown().length === 1) || null"
                  (click)="$event.preventDefault(); show(medium.kind, !on)"
                />
              </div>
            }
          </section>
        }
        <section class="card" aria-labelledby="playback-title">
          <h2 id="playback-title" class="card-title mb-4" i18n>Playback</h2>
          @if (kinds.all.length) {
            <app-setting-switch
              label="Sound in Explore"
              i18n-label
              hint="The button on a card changes it too."
              i18n-hint
              [preference]="sound"
            />
          }
          @if (stories) {
            <app-setting-select
              label="Speed of stories"
              i18n-label
              hint="You can also change it while a story plays."
              i18n-hint
              [options]="speeds"
              [preference]="speed"
            />
          }
        </section>
      </div>
    </div>
  `,
})
export class ExploreSettings {
  protected readonly kinds = inject(FeedKinds);
  protected readonly stories = inject(Instance).opens('story');
  protected readonly sound = EXPLORE_SOUND;
  protected readonly speed = STORY_SPEED;
  protected readonly speeds = STORY_SPEEDS.map((value) => ({ value, name: speedName(value) }));

  protected show(kind: PublicationKind, on: boolean): void {
    this.kinds.show(kind, on);
  }
}

const speedName = (rate: number) => formatNumber(rate) + '×';
