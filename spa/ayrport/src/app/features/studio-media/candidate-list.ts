import { DatePipe } from '@angular/common';
import { Component, input, output } from '@angular/core';
import type { MediaJob } from './job-client';

export const pendingStates = ['reserved', 'running', 'checking'];
@Component({
  selector: 'app-candidate-list',
  imports: [DatePipe],
  template: `
    @for (row of rows(); track row.job.id) {
      @let job = row.job;
      <div class="border-t border-line py-2">
        <p>{{ job.operation }} · {{ job.model }} · {{ job.state }}</p>
        @if (job.operation === 'voice') {
          <p>{{ job.voice }} · {{ job.language }} · {{ job.createdAt | date: 'medium' }}</p>
        }
        @if (job.chargePending) {
          <p>
            Ask the operator to check receipt <code class="break-all">{{ job.id }}</code> before
            trying again.
          </p>
        }
        @if (
          row.problem &&
          (pending.includes(job.state) || job.state === 'ready' || job.state === 'accepted')
        ) {
          <p>{{ row.problem }}</p>
        } @else if (job.state === 'ready' || job.state === 'accepted') {
          <button
            type="button"
            class="btn btn-secondary"
            [disabled]="working()"
            (click)="inspect.emit(job)"
          >
            Preview
          </button>
        }
        @if (job.state === 'ready' || pending.includes(job.state)) {
          <button
            type="button"
            class="btn btn-secondary"
            [disabled]="working()"
            (click)="reject.emit(job)"
          >
            {{ job.state === 'ready' ? 'Reject' : 'Cancel' }}
          </button>
        }
      </div>
    }
    @if (page() > 1 || hasMore()) {
      <div class="flex items-center gap-2">
        <button
          type="button"
          class="btn btn-secondary"
          [disabled]="working() || page() === 1"
          (click)="navigate.emit(page() - 1)"
        >
          Previous jobs
        </button>
        <span>Page {{ page() }}</span>
        <button
          type="button"
          class="btn btn-secondary"
          [disabled]="working() || !hasMore()"
          (click)="navigate.emit(page() + 1)"
        >
          Next jobs
        </button>
      </div>
    }
  `,
})
export class CandidateList {
  readonly rows = input.required<{ job: MediaJob; problem: string }[]>();
  readonly page = input.required<number>();
  readonly hasMore = input.required<boolean>();
  readonly working = input.required<boolean>();
  readonly navigate = output<number>();
  readonly inspect = output<MediaJob>();
  readonly reject = output<MediaJob>();
  protected readonly pending = pendingStates;
}
