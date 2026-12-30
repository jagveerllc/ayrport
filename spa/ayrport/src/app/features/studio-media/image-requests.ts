import { Component, input, signal, type SimpleChanges } from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { ArtEditor } from '../art-editor/art-editor';
import { base64, type MediaJob } from './job-client';
import { CandidateList } from './candidate-list';
import { CandidateReview } from './candidate-review';
interface Transfer {
  notice: string;
  revision: number;
  prompt: string;
  image?: string;
  mask?: string;
}
@Component({
  selector: 'app-image-requests',
  imports: [FormsModule, CandidateList],
  templateUrl: './image-requests.html',
})
export class ImageRequests extends CandidateReview {
  protected readonly format = 'image/png';
  protected scope() {
    return 'image' as const;
  }
  readonly editor = input.required<ArtEditor>();
  readonly revision = input.required<number>();
  protected readonly request = signal<Transfer | null>(null);
  protected prompt = '';
  protected masked = false;

  override ngOnChanges(changes: SimpleChanges) {
    super.ngOnChanges(changes);
    if (changes['base'] || changes['editor']) {
      this.request.set(null);
      this.prompt = '';
      this.masked = false;
    }
  }

  protected review() {
    const service = this.offer()?.capability;
    if (!service?.enabled || !this.prompt.trim()) return;
    void this.run(async () => {
      const base = this.base();
      const editor = this.editor();
      const request: Transfer = {
        notice: service.notice,
        revision: this.revision(),
        prompt: this.prompt,
      };
      if (this.masked) {
        const [image, mask] = await editor.editInputs();
        request.image = await base64(image);
        request.mask = await base64(mask);
      }
      if (this.active && base === this.base() && editor === this.editor())
        this.request.set(request);
    });
  }
  protected send(request: Transfer) {
    const service = this.offer()?.capability;
    if (
      this.request() !== request ||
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
        await this.refresh(1);
      }
    });
  }
  protected accept(job: MediaJob, file: File) {
    void this.run(async () => {
      const accepted = await this.acceptPreview(job);
      const preview = this.result();
      if (!accepted || !preview) return;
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
}
