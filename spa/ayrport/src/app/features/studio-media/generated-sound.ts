import { Component, computed, input, output, signal } from '@angular/core';
import { sha256 } from '@/shared/utils/sha256';
import { FormsModule } from '@angular/forms';
import { CandidateList } from './candidate-list';
import { CandidateReview } from './candidate-review';
import type { MediaJob } from './job-client';

export interface GeneratedTake {
  file: File;
  credit: string;
  evidence: MediaJob;
}
interface Transfer {
  operation: 'voice' | 'audio';
  notice: string;
  prompt: string;
  voice?: string;
  language?: string;
  pace?: number;
}

@Component({
  selector: 'app-generated-sound',
  imports: [FormsModule, CandidateList],
  templateUrl: './generated-sound.html',
})
export class GeneratedSound extends CandidateReview {
  readonly mode = input<'voice' | 'audio'>('audio');
  readonly text = input('');
  readonly accepted = output<GeneratedTake>();
  private transcript = '';
  protected readonly format = 'audio/wav';
  protected readonly service = computed(() => this.offer()?.[this.mode()]);
  protected readonly voiceOffer = computed(() => this.offer()?.voice);
  protected readonly request = signal<Transfer | null>(null);
  protected prompt = '';
  protected voice = '';
  protected language = '';
  protected pace = 1;
  protected rights = false;

  protected override async refresh() {
    if (this.mode() === 'voice') {
      const text = this.text();
      const digest = await sha256(new Blob([text]));
      if (!this.active || text !== this.text()) return;
      this.transcript = digest;
    }
    await super.refresh();
  }
  protected matches(job: MediaJob) {
    return (
      job.operation === this.mode() &&
      (job.operation !== 'voice' || job.transcriptSha256 === this.transcript)
    );
  }
  protected review() {
    this.rights = false;
    const operation = this.mode(),
      service = this.service();
    const prompt = operation === 'voice' ? this.text() : this.prompt.trim();
    if (!service?.enabled || !prompt.trim() || prompt.length > 800) return;
    const settings =
      operation === 'voice' ? { voice: this.voice, language: this.language, pace: this.pace } : {};
    this.request.set({ operation, prompt, notice: service.notice, ...settings });
  }
  protected current(order: Transfer) {
    return (
      order.operation === this.mode() &&
      order.notice === this.service()?.notice &&
      (order.operation !== 'voice' || order.prompt === this.text())
    );
  }
  protected send(order: Transfer) {
    const service = this.service();
    if (!this.rights || !this.current(order) || !service?.enabled) return;
    this.request.set(null);
    this.rights = false;
    void this.run(async () => {
      try {
        await this.client.submit(this.base(), service, order.prompt, { ...order, rights: true });
        this.prompt = '';
      } finally {
        await this.refresh();
      }
    });
  }
  protected accept(job: MediaJob, file: File) {
    void this.run(async () => {
      if (
        job.operation === 'voice' &&
        job.transcriptSha256 !== (await sha256(new Blob([this.text()])))
      ) {
        throw new Error('The paragraph changed. Review a matching take.');
      }
      const evidence =
        job.state === 'accepted' ? job : await this.client.decide(this.base(), job, 'accept');
      if (
        !this.active ||
        evidence.state !== 'accepted' ||
        evidence.id !== this.result()?.job.id ||
        !this.matches(evidence)
      )
        return;
      const credit =
        (evidence.voice ? 'Synthetic voice ' + evidence.voice : 'Generated audio') +
        ' · ' +
        evidence.model.slice(0, 170) +
        ' · ' +
        evidence.createdAt.slice(0, 10);
      this.dismiss();
      this.accepted.emit({ file, credit, evidence });
      if (this.active) await this.refresh();
    });
  }
}
