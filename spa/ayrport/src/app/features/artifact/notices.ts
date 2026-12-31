import { Component, computed, input } from '@angular/core';
import { changedFiles } from './project';
import type { ProjectSession } from './project-session';

/** What somebody has to know about the draft wherever they are on its page: that somebody else changed it, or what went wrong. */
@Component({
  selector: 'app-draft-notices',
  template: `
    @let state = session();
    @if (state.staleLink()) {
      <div class="notice notice-info mt-4 flex-wrap items-center justify-between" role="alert">
        <p>
          The draft changed after this link was made. Look at the files as they are now before you
          publish.
        </p>
        <button type="button" class="btn btn-secondary btn-sm" (click)="state.staleLink.set(false)">
          Dismiss
        </button>
      </div>
    }
    @if (state.draft.state() === 'conflict') {
      <div class="notice notice-info mt-4 flex-col" role="alert" data-testid="draft-conflict">
        <p>
          <strong>There is a newer draft or version of this title.</strong> What you wrote is still
          here, and isn’t saved.
        </p>
        @if (state.comparison()) {
          <p class="wrap-anywhere">
            {{
              differences().length
                ? 'Not alike: ' + differences().join(', ')
                : 'The files are alike. Only the versions of the title changed.'
            }}
          </p>
          <div class="flex flex-wrap gap-2">
            <button
              type="button"
              class="btn btn-secondary btn-sm"
              [disabled]="!!state.activity()"
              (click)="state.reopen()"
            >
              Take the newer one
            </button>
            <button
              type="button"
              class="btn btn-primary btn-sm"
              [disabled]="!!state.activity()"
              (click)="keep()"
            >
              Keep mine for everybody
            </button>
          </div>
        } @else {
          <button
            type="button"
            class="btn btn-secondary btn-sm"
            [disabled]="!!state.activity()"
            (click)="compare()"
          >
            Compare
          </button>
        }
      </div>
    }
    @if (state.problem() || state.draft.problem(); as problem) {
      <p class="mt-4 wrap-anywhere text-danger-fg" role="alert" data-testid="draft-problem">
        {{ problem }}
      </p>
    }
    @if (state.notice(); as notice) {
      <p class="mt-4 wrap-anywhere text-fg-2" role="status">{{ notice }}</p>
    }
  `,
})
export class DraftNotices {
  readonly session = input.required<ProjectSession>();
  protected readonly differences = computed(() => {
    const comparison = this.session().comparison();
    const project = this.session().project();
    return comparison && project ? changedFiles(project, comparison.other.draft?.content) : [];
  });
  protected readonly compare = () => {
    const session = this.session();
    void session.run('Comparing', () => session.compare());
  };
  protected readonly keep = () => {
    const session = this.session();
    void session.run('Saving', () => session.keepMine());
  };
}
