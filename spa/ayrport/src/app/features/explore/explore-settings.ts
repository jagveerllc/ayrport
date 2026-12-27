import { Component, computed, effect, inject, signal } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { formatNumber } from '@jagveerllc/platform/i18n';
import { Preferences } from '@jagveerllc/platform/preferences';
import { SettingSelect, SettingSwitch } from '@jagveerllc/platform/settings';
import { ToastService } from '@jagveerllc/platform/ui';
import type { PublicationKind } from '@/api/types';
import { Instance } from '@/core/instance';
import {
  EXPLORE_SOUND,
  FEED_ORDER,
  type FeedOrder,
  ONLY_FOLLOWED,
  SHOW_MATURE,
  SHOW_SEEN,
  SHOW_WON,
  STORY_SPEED,
  STORY_SPEEDS,
} from '@/core/preferences';
import { FeedChoice } from './feed-choice';

/** `/settings/explore`: how Explore picks its titles, what it leaves out, and how titles play. */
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
        @if (choice.all.length) {
          <section class="card" aria-labelledby="feed-order-title" data-testid="feed-order">
            <h2 id="feed-order-title" class="card-title" i18n>How Explore picks titles</h2>
            <p id="feed-order-hint" class="mt-1 mb-4 text-sm text-fg-2" i18n>
              Every type of title gets its turn in each of these, and about one title in five is
              picked at random.
            </p>
            <div role="radiogroup" aria-labelledby="feed-order-title">
              @for (order of orders(); track order.value) {
                <div class="setting setting-inline">
                  <label class="min-w-0 flex-1 text-sm" [for]="'order-' + order.value">
                    <span class="block font-medium text-fg">{{ order.name }}</span>
                    <span class="text-fg-2">{{ order.about }}</span>
                  </label>
                  <input
                    type="radio"
                    class="checkbox"
                    name="feed-order"
                    [id]="'order-' + order.value"
                    [value]="order.value"
                    [checked]="choice.order() === order.value"
                    (change)="pick(order.value)"
                  />
                </div>
              }
            </div>
          </section>
        }
        @if (choice.all.length > 1) {
          <section class="card" aria-labelledby="feed-kinds-title" data-testid="feed-kinds">
            <h2 id="feed-kinds-title" class="card-title" i18n>Types of titles</h2>
            <p id="feed-kinds-hint" class="mt-1 mb-4 text-sm text-fg-2" i18n>
              Turn off what you’d rather not see. One type always stays on.
            </p>
            @for (medium of choice.all; track medium.kind) {
              @let on = choice.shown().includes(medium.kind);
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
                  [attr.aria-disabled]="(on && choice.shown().length === 1) || null"
                  (click)="$event.preventDefault(); show(medium.kind, !on)"
                />
              </div>
            }
          </section>
        }
        @if (choice.all.length) {
          <section class="card" aria-labelledby="feed-shows-title" data-testid="feed-shows">
            <h2 id="feed-shows-title" class="card-title mb-4" i18n>What else Explore shows</h2>
            @if (signedIn()) {
              <app-setting-switch
                label="Only creators you follow"
                i18n-label
                hint="Nothing from anybody else."
                i18n-hint
                [preference]="onlyFollowed"
              />
              <app-setting-switch
                label="What you’ve already seen"
                i18n-label
                hint="When this is off, Ayrport remembers for 180 days what Explore showed you."
                i18n-hint
                [preference]="seen"
              />
              @if (choice.hidesSeen()) {
                <div class="setting">
                  <p class="text-sm text-fg-2" i18n>
                    Start over to see everything again. Ayrport forgets what you’ve seen until now.
                  </p>
                  <button
                    type="button"
                    class="btn btn-secondary self-start"
                    [disabled]="startingOver()"
                    (click)="startOver()"
                    data-testid="start-over"
                    i18n
                  >
                    Start over
                  </button>
                </div>
              }
              @if (games) {
                <app-setting-switch label="Challenges you’ve won" i18n-label [preference]="won" />
              }
            }
            <app-setting-switch
              label="Mature themes"
              i18n-label
              hint="Each title still asks before it opens."
              i18n-hint
              [preference]="mature"
            />
            @if (!signedIn()) {
              <div class="setting">
                <p class="text-sm text-fg-2" i18n>
                  Sign in for a feed that goes by what you like, to see only creators you follow, or
                  to leave out what you’ve already seen.
                </p>
                <button
                  type="button"
                  class="btn btn-secondary self-start"
                  (click)="auth.login('/settings/explore')"
                  i18n
                >
                  Sign in
                </button>
              </div>
            }
          </section>
        }
        <section class="card" aria-labelledby="playback-title">
          <h2 id="playback-title" class="card-title mb-4" i18n>Playback</h2>
          @if (choice.all.length) {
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
  private readonly preferences = inject(Preferences);
  private readonly toast = inject(ToastService);
  protected readonly auth = inject(AuthService);
  protected readonly signedIn = this.auth.isAuthenticated;
  protected readonly choice = inject(FeedChoice);
  protected readonly games = this.choice.all.some(({ kind }) => kind === 'game');
  protected readonly stories = inject(Instance).opens('story');
  protected readonly orders = computed(() =>
    this.choice.orders().map((value) => ({ value, ...ORDER_TEXTS[value]() }))
  );
  protected readonly startingOver = signal(false);
  protected readonly onlyFollowed = ONLY_FOLLOWED;
  protected readonly seen = SHOW_SEEN;
  protected readonly won = SHOW_WON;
  protected readonly mature = SHOW_MATURE;
  protected readonly sound = EXPLORE_SOUND;
  protected readonly speed = STORY_SPEED;
  protected readonly speeds = STORY_SPEEDS.map((value) => ({ value, name: speedName(value) }));

  constructor() {
    let kept = this.choice.hidesSeen();
    effect(() => {
      const hides = this.choice.hidesSeen();
      // Nobody needs the list of what they have seen any more once they see everything again.
      if (kept && !hides && this.signedIn())
        this.choice.startOver().subscribe({ error: () => undefined });
      kept = hides;
    });
  }

  protected pick(order: FeedOrder): void {
    void this.preferences.set(FEED_ORDER, order);
  }

  protected show(kind: PublicationKind, on: boolean): void {
    this.choice.show(kind, on);
  }

  protected startOver(): void {
    this.startingOver.set(true);
    this.choice.startOver().subscribe({
      next: () => {
        this.startingOver.set(false);
        this.toast.success($localize`Explore starts over. You’ll see everything again.`);
      },
      error: () => {
        this.startingOver.set(false);
        this.toast.warning($localize`Couldn’t start over. Try again.`);
      },
    });
  }
}

const speedName = (rate: number) => formatNumber(rate) + '×';

const ORDER_TEXTS: Record<FeedOrder, () => { name: string; about: string }> = {
  random: () => ({
    name: $localize`Random`,
    about: $localize`Every title is as likely as any other.`,
  }),
  trending: () => ({
    name: $localize`Trending`,
    about: $localize`What people liked and played most this week.`,
  }),
  experimental: () => ({
    name: $localize`Experimental`,
    about: $localize`New titles, and those that few people have found.`,
  }),
  personalized: () => ({
    name: $localize`Personalized`,
    about: $localize`More like what you liked, saved and played, and from creators you follow.`,
  }),
};
