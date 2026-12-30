import { pendingStates } from './candidate-list';
import {
  Directive,
  computed,
  inject,
  input,
  output,
  signal,
  type OnChanges,
  type OnDestroy,
  type SimpleChanges,
} from '@angular/core';
import { errorMessage } from '@jagveerllc/platform/http';
import { JobClient, type JobList, type JobScope, type MediaJob } from './job-client';

/** Only handles private candidates. Editors explicitly decide what to insert on acceptance. */
@Directive()
export abstract class CandidateReview implements OnChanges, OnDestroy {
  protected abstract scope(): JobScope;
  protected abstract readonly format: 'audio/wav' | 'image/png';
  readonly base = input.required<string>();
  readonly busy = output<boolean>();
  protected readonly client = inject(JobClient);
  protected readonly offer = signal<JobList | null>(null);
  protected readonly page = signal(1);
  protected readonly rows = computed(
    () => this.offer()?.jobs.map((job) => ({ job, problem: this.previewProblem(job) })) ?? []
  );
  protected readonly working = signal(false);
  protected readonly error = signal('');
  protected readonly result = signal<{ job: MediaJob; file: File; url: string } | null>(null);

  private timer?: ReturnType<typeof setTimeout>;
  private generation = 0;
  private listedScope?: JobScope;
  protected active = true;
  ngOnChanges(changes: SimpleChanges) {
    if (!changes['base'] && this.scope() === this.listedScope) return;
    this.listedScope = this.scope();
    this.dismiss();
    this.offer.set(null);
    this.error.set('');
    void this.refresh(1);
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
  protected navigate(page: number) {
    void this.run(async () => {
      this.dismiss();
      await this.refresh(page);
    });
  }
  protected async refresh(page = this.page()) {
    if (!this.active) return;
    clearTimeout(this.timer);
    const generation = ++this.generation;
    const scope = this.scope();
    try {
      const list = await this.client.list(this.base(), scope, page);
      if (!this.active || generation !== this.generation) return;
      // Poll all pending work in this editor, independent of what can currently be inserted.
      const jobs = list.jobs.filter(
        (j) => j.operation === scope || (scope === 'image' && j.operation === 'edit')
      );
      this.offer.set({ ...list, jobs });
      this.page.set(page);
      const preview = this.result();
      if (preview && !this.available(preview.job)) this.dismiss();
      if (jobs.some((j) => pendingStates.includes(j.state)))
        this.timer = setTimeout(() => void this.refresh(), 4000);
    } catch (e) {
      if (this.active && generation === this.generation) this.error.set(errorMessage(e));
    }
  }
  protected async run(fn: () => Promise<void>) {
    if (this.working() || !this.active) return;
    this.error.set('');
    this.busy.emit(true);
    this.working.set(true);
    try {
      await fn();
    } catch (e) {
      this.error.set(e instanceof Error && !('status' in e) ? e.message : errorMessage(e));
    } finally {
      if (this.active) this.busy.emit(false);
      this.working.set(false);
    }
  }
  protected previewProblem(job: MediaJob): string {
    const list = this.offer();
    const scope = this.scope();
    const provider = scope === 'image' ? list?.capability : list?.[scope];
    if (!provider?.enabled || job.notice !== provider.notice) return 'Provider terms changed.';
    if (!(Date.parse(job.expiresAt) > Date.now())) return 'This candidate expired.';
    return '';
  }
  private available(job: MediaJob) {
    const current = this.offer()?.jobs.find((j) => j.id === job.id);
    return (
      this.active &&
      current?.state === job.state &&
      (job.state === 'ready' || job.state === 'accepted') &&
      !this.previewProblem(job)
    );
  }
  protected inspect(job: MediaJob) {
    void this.run(async () => {
      this.dismiss();
      if (!this.available(job)) return;
      const blob = await this.client.result(this.base(), job);
      if (!this.available(job)) return;
      if (blob.type !== this.format) throw new Error('This file is not a checked candidate.');
      const file = new File([blob], this.format === 'audio/wav' ? 'clip.wav' : 'image.png', {
        type: blob.type,
      });
      this.result.set({ job, file, url: URL.createObjectURL(file) });
    });
  }
  protected async acceptPreview(job: MediaJob) {
    if (this.result()?.job !== job || !this.available(job)) {
      this.dismiss();
      await this.refresh();
      return;
    }
    const base = this.base();
    const scope = this.scope();
    const accepted = job.state === 'accepted' ? job : await this.client.decide(base, job, 'accept');
    if (!this.active || base !== this.base() || scope !== this.scope()) return;
    if (
      this.result()?.job !== job ||
      !this.available(job) ||
      accepted.id !== job.id ||
      accepted.operation !== job.operation ||
      accepted.state !== 'accepted' ||
      accepted.candidateSha256 !== job.candidateSha256 ||
      this.previewProblem(accepted)
    ) {
      this.dismiss();
      await this.refresh();
      return;
    }
    return accepted;
  }
  protected reject(job: MediaJob) {
    void this.run(async () => {
      await this.client.decide(this.base(), job, 'cancel');
      this.dismiss();
      await this.refresh();
    });
  }
}
