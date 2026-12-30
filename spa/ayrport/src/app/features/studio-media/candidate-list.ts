import { Component, input, output } from '@angular/core';
import type { MediaJob } from './job-client';

export const pendingStates = ['reserved', 'running', 'checking'];
@Component({
  selector: 'app-candidate-list',
  template: ` @for (job of jobs(); track job.id) {
    <div class="border-t border-line py-2">
      <p>{{ job.operation }} · {{ job.model }} · {{ job.state }}</p>
      @if (job.chargePending) {
        <p>
          Ask the operator to check receipt <code class="break-all">{{ job.id }}</code> before
          trying again.
        </p>
      }
      @if (job.state === 'ready' || job.state === 'accepted') {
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
  }`,
})
export class CandidateList {
  readonly jobs = input.required<MediaJob[]>();
  readonly working = input.required<boolean>();
  readonly inspect = output<MediaJob>();
  readonly reject = output<MediaJob>();
  protected readonly pending = pendingStates;
}
