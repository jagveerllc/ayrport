import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';

export interface MediaJob {
  chargePending?: boolean;
  voice?: string;
  language?: string;
  pace?: number;
  notice?: string;
  acceptedAt?: string;
  rightsApprovedAt?: string;
  candidateSha256?: string;
  transcriptSha256?: string;
  id: string;
  operation: string;
  state: string;
  model: string;
  createdAt: string;
  expiresAt: string;
}
export interface JobOffer {
  enabled: boolean;
  model: string;
  notice: string;
  disclosure: string;
  maxCostMicros: number;
}
export type JobScope = 'voice' | 'audio' | 'image';
export interface JobList {
  hasMore: boolean;
  capability: JobOffer;
  voice?: JobOffer & { voices: string[]; languages: string[] };
  audio?: JobOffer;
  jobs: MediaJob[];
}
export function base64(blob: Blob): Promise<string> {
  if (blob.size > 4 * 1024 * 1024) throw new Error('Use an image under 4 MiB.');
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onerror = () => reject(new Error('Could not read the file.'));
    reader.onload = () => resolve((reader.result as string).split(',')[1]);
    reader.readAsDataURL(blob);
  });
}

@Injectable({ providedIn: 'root' })
export class JobClient {
  private readonly http = inject(HttpClient);
  list(base: string, scope: JobScope, page: number) {
    return firstValueFrom(
      this.http.get<JobList>(base + '/media-jobs', { ...inlineErrors(), params: { scope, page } })
    );
  }
  submit(base: string, offer: JobOffer, prompt: string, params: object) {
    return firstValueFrom(
      this.http.post<MediaJob>(
        base + '/media-jobs',
        {
          ...params,
          prompt,
          requestId: crypto.randomUUID(),
          notice: offer.notice,
          approved: true,
        },
        inlineErrors()
      )
    );
  }
  decide(base: string, job: MediaJob, action: 'cancel' | 'accept') {
    return firstValueFrom(
      this.http.post<MediaJob>(base + '/media-jobs/' + job.id + '/' + action, {}, inlineErrors())
    );
  }
  result(base: string, job: MediaJob) {
    return firstValueFrom(
      this.http.get(base + '/media-jobs/' + job.id + '/result', {
        ...inlineErrors(),
        responseType: 'blob',
      })
    );
  }
}
