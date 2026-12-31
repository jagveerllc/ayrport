import { httpResource } from '@angular/common/http';
import { Component, input } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';

/** `GET /api/workspaces/{id}/works/{workId}/achievements`: one of the active version's file, with how many unlocked it. */
export interface StudioAchievement {
  id: string;
  title: string;
  description: string;
  hidden: boolean;
  players: number;
  testPlayers: number;
}

/** The achievements that a title's file has. They change with another version. */
@Component({
  selector: 'app-studio-achievements',
  imports: [LoadErrorComponent],
  template: `
    @if (achievements.hasValue()) {
      <section class="card" aria-labelledby="achievements-title" data-testid="studio-achievements">
        <h2 id="achievements-title" class="section-title">Achievements</h2>
        <p class="mt-2 text-sm text-fg-2">
          They are in <code>achievements</code> in the live version’s <code>ayr.json</code>. To add
          or change one, make another version. Whoever unlocked one keeps it while its
          <code>id</code> stays.
        </p>
        @if (achievements.value().length) {
          <ul class="mt-5 divide-y divide-line">
            @for (one of achievements.value(); track one.id) {
              <li class="py-3 wrap-anywhere">
                <p class="font-medium" dir="auto">{{ one.title }}</p>
                @if (one.description) {
                  <p class="mt-0.5 text-sm text-fg-2" dir="auto">{{ one.description }}</p>
                }
                <p class="mt-0.5 text-xs text-fg-3">
                  <code>{{ one.id }}</code>
                  @if (one.hidden) {
                    · Hidden until somebody unlocks it
                  }
                  · {{ one.players }} {{ one.players === 1 ? 'player' : 'players' }}
                  @if (one.testPlayers) {
                    · {{ one.testPlayers }} in tests
                  }
                </p>
              </li>
            }
          </ul>
        } @else {
          <p class="mt-5 text-sm text-fg-3">The live version has none.</p>
        }
      </section>
    } @else if (achievements.error()) {
      <app-load-error
        message="The achievements could not be loaded."
        (retry)="achievements.reload()"
      />
    }
  `,
})
export class StudioAchievementsComponent {
  readonly base = input.required<string>();
  /** The live version. Another one can have others. */
  readonly release = input<string | null>(null);
  protected readonly achievements = httpResource<StudioAchievement[]>(() => {
    this.release();
    return { url: `${this.base()}/achievements`, ...inlineErrors() };
  });
}
