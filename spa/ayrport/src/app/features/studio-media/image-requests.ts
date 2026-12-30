import {
  Component,
  inject,
  input,
  output,
  signal,
  type OnDestroy,
  type OnInit,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage } from '@jagveerllc/platform/http';
import type { ArtEditor } from '../art-editor/art-editor';
import { base64, JobClient, type JobList, type MediaJob } from './job-client';

interface Transfer {
  notice: string;
  revision: number;
  prompt: string;
  image?: string;
  mask?: string;
}
@Component({
  selector: 'app-image-requests',
  imports: [FormsModule],
  templateUrl: './image-requests.html',
})
export class ImageRequests implements OnInit, OnDestroy {
  readonly editor = input.required<ArtEditor>();
  readonly base = input.required<string>();
  readonly revision = input.required<number>();
  readonly busy = output<boolean>();
  protected readonly client = inject(JobClient);
  protected readonly offer = signal<JobList | null>(null);
  protected readonly working = signal(false);
  protected readonly error = signal('');
  protected readonly request = signal<Transfer | null>(null);
  protected readonly result = signal<{ job: MediaJob; file: File; url: string } | null>(null);
  protected readonly pending = ['reserved', 'running', 'checking'];
  private timer?: ReturnType<typeof setTimeout>;
  private active = true;
  protected prompt = '';
  protected masked = false;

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
      this.offer.set(list);
      if (list.jobs.some((j) => this.pending.includes(j.state)))
        this.timer = setTimeout(() => void this.refresh(), 4000);
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }
  private async run(fn: () => Promise<void>) {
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
  protected review() {
    const service = this.offer()?.capability;
    if (!service?.enabled || !this.prompt.trim()) return;
    void this.run(async () => {
      const request: Transfer = {
        notice: service.notice,
        revision: this.revision(),
        prompt: this.prompt,
      };
      if (this.masked) {
        const [image, mask] = await this.editor().editInputs();
        request.image = await base64(image);
        request.mask = await base64(mask);
      }
      this.request.set(request);
    });
  }
  protected send(request: Transfer) {
    const service = this.offer()?.capability;
    if (
      !service?.enabled ||
      service.notice !== request.notice ||
      request.revision !== this.revision()
    )
      return;
    this.request.set(null);
    void this.run(async () => {
      try {
        await this.client.submit(this.base(), service, request.prompt, {
          image: request.image,
          mask: request.mask,
        });
        this.prompt = '';
      } finally {
        await this.refresh();
      }
    });
  }
  protected inspect(job: MediaJob) {
    void this.run(async () => {
      this.dismiss();
      const blob = await this.client.result(this.base(), job);
      if (!this.active) return;
      if (blob.type !== 'image/png') throw new Error('This file is not a checked image.');
      const file = new File([blob], 'image.png', { type: blob.type });
      this.result.set({ job, file, url: URL.createObjectURL(file) });
    });
  }
  protected accept(job: MediaJob, file: File) {
    void this.run(async () => {
      const accepted =
        job.state === 'accepted' ? job : await this.client.decide(this.base(), job, 'accept');
      const preview = this.result();
      if (!this.active || !preview) return;
      this.result.set({ ...preview, job: accepted });
      await this.editor().addImage(
        file,
        (job.operation === 'edit' ? 'Edited' : 'Generated') +
          ' with ' +
          job.model.slice(0, 170) +
          ' · ' +
          job.createdAt.slice(0, 10)
      );
      this.dismiss();
      await this.refresh();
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
