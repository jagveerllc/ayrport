import {
  Component,
  computed,
  input,
  output,
  resource,
  signal,
  type SimpleChanges,
} from '@angular/core';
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
  private readonly transcript = resource({
    params: () => (this.mode() === 'voice' ? this.text() : undefined),
    loader: ({ params }) => sha256(new Blob([params])),
  });
  protected readonly format = 'audio/wav';
  protected readonly service = computed(() => this.offer()?.[this.mode()]);
  protected readonly voiceOffer = computed(() => this.offer()?.voice);
  protected readonly request = signal<Transfer | null>(null);
  protected prompt = '';
  protected voice = '';
  protected language = '';
  protected pace = 1;
  protected rights = false;

  override ngOnChanges(changes: SimpleChanges) {
    super.ngOnChanges(changes);
    this.rights = false;
    if (changes['text']) this.dismiss();
    if (changes['base'] || changes['mode']) {
      this.request.set(null);
      this.prompt = '';
    }
  }
  protected scope() {
    return this.mode();
  }
  protected override previewProblem(job: MediaJob) {
    if (job.operation === 'voice') {
      if (!this.text()) return 'Select the matching paragraph to use this take.';
      if (this.transcript.error()) return 'Could not verify this paragraph.';
      if (!this.transcript.hasValue()) return 'Checking paragraph…';
      if (job.transcriptSha256 !== this.transcript.value()) return 'For a different paragraph.';
    }
    return super.previewProblem(job);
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
    if (this.request() !== order || !this.rights || !this.current(order) || !service?.enabled)
      return;
    this.request.set(null);
    this.rights = false;
    void this.run(async () => {
      try {
        await this.client.submit(this.base(), service, order.prompt, { ...order, rights: true });
        this.prompt = '';
      } finally {
        await this.refresh(1);
      }
    });
  }
  protected accept(job: MediaJob, file: File) {
    void this.run(async () => {
      const evidence = await this.acceptPreview(job);
      if (!evidence || this.result()?.job !== job) return;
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
