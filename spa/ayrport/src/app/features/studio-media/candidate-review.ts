import { pendingStates } from './candidate-list';
import {
  Directive,
  inject,
  input,
  output,
  signal,
  type OnDestroy,
  type OnInit,
} from '@angular/core';
import { errorMessage } from '@jagveerllc/platform/http';
import { JobClient, type JobList, type MediaJob } from './job-client';

/** Only handles private candidates. Editors explicitly decide what to insert on acceptance. */
@Directive()
export abstract class CandidateReview implements OnInit, OnDestroy {
  protected abstract matches(job: MediaJob): boolean;
  protected abstract readonly format: 'audio/wav' | 'image/png';
  readonly base = input.required<string>();
  readonly busy = output<boolean>();
  protected readonly client = inject(JobClient);
  protected readonly offer = signal<JobList | null>(null);
  protected readonly working = signal(false);
  protected readonly error = signal('');
  protected readonly result = signal<{ job: MediaJob; file: File; url: string } | null>(null);

  private timer?: ReturnType<typeof setTimeout>;
  protected active = true;
  ngOnInit() {
    void this.refresh();
  }
  ngOnDestroy() {
    this.active = false;
    clearTimeout(this.timer);
    this.dismiss();
  }
  protected dismiss() {
    const result = this.result();
    if (result) URL.revokeObjectURL(result.url);
    this.result.set(null);
  }
  protected async refresh() {
    clearTimeout(this.timer);
    try {
      const list = await this.client.list(this.base());
      if (!this.active) return;
      list.jobs = list.jobs.filter((job) => this.matches(job));
      this.offer.set(list);
      if (list.jobs.some((j) => pendingStates.includes(j.state)))
        this.timer = setTimeout(() => void this.refresh(), 4000);
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }
  protected async run(fn: () => Promise<void>) {
    if (this.working()) return;
    this.error.set('');
    this.busy.emit(true);
    this.working.set(true);
    try {
      await fn();
    } catch (e) {
      this.error.set(e instanceof Error && !('status' in e) ? e.message : errorMessage(e));
    } finally {
      this.busy.emit(false);
      this.working.set(false);
    }
  }
  protected inspect(job: MediaJob) {
    void this.run(async () => {
      this.dismiss();
      const blob = await this.client.result(this.base(), job);
      if (!this.active) return;
      if (blob.type !== this.format) throw new Error('This file is not a checked candidate.');
      const file = new File([blob], this.format === 'audio/wav' ? 'clip.wav' : 'image.png', {
        type: blob.type,
      });
      this.result.set({ job, file, url: URL.createObjectURL(file) });
    });
  }
  protected reject(job: MediaJob) {
    void this.run(async () => {
      await this.client.decide(this.base(), job, 'cancel');
      this.dismiss();
      await this.refresh();
    });
  }
}
