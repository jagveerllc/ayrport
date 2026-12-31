import { HttpClient, HttpEventType, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { UPLOAD_HTTP, inlineErrors } from '@jagveerllc/platform/http';
import { filter, firstValueFrom, takeWhile, tap } from 'rxjs';
import { MIB } from '@/shared/utils/format-size';
import { poll } from '@/shared/utils/poll';

export type UploadStatus = 'Pending' | 'Processing' | 'Ready' | 'Failed';

export interface WorkUpload {
  id: string;
  status: UploadStatus;
  bytes: number;
  /** The title and the version that it became, or that were there already. */
  workId: string | null;
  releaseId: string | null;
  version?: string | null;
  errorCode: string | null;
  /** Why it failed and what to change. */
  detail: string | null;
}

/** How large a file can be for the server. */
export const MAX_UPLOAD = 256 * MIB;
const MEDIA_TYPE = 'application/vnd.ayrport.ayr+zip';

export interface Sending {
  /** The title that it has to be a version of. */
  work?: string | null;
  /** The revision of the draft that it was made of. */
  draft?: string;
  /** From 0 to 100. */
  progress: (percent: number) => void;
  /** False once nobody waits for it any more. */
  active: () => boolean;
}

/** Sends an `.ayr` file and follows its check, for a finished file and for one that Studio packed. */
@Injectable({ providedIn: 'root' })
export class WorkUploads {
  private readonly http = inject(HttpClient);
  private readonly uploads = inject(UPLOAD_HTTP);

  private readonly url = (workspace: string) =>
    `/api/workspaces/${encodeURIComponent(workspace)}/uploads`;

  async send(
    workspace: string,
    file: Blob,
    { work, draft, progress, active }: Sending
  ): Promise<WorkUpload> {
    progress(0);
    const response = await firstValueFrom(
      this.uploads
        .post<WorkUpload>(this.url(workspace), file, {
          ...inlineErrors(),
          headers: { 'Content-Type': MEDIA_TYPE },
          params: { ...(work && { work }), ...(draft && { draft }) },
          observe: 'events',
          reportProgress: true,
        })
        .pipe(
          takeWhile(active),
          tap((event) => {
            if (event.type === HttpEventType.UploadProgress && event.total)
              progress(Math.round((100 * event.loaded) / event.total));
          }),
          filter(
            (event): event is HttpResponse<WorkUpload> => event.type === HttpEventType.Response
          )
        )
    );
    if (!response.body) throw new Error('Empty upload response');
    progress(100);
    return response.body;
  }

  /** The upload once it is checked. Null when that takes too long, or nobody waits for it any more. */
  follow(
    workspace: string,
    id: string,
    { active, seen }: { active: () => boolean; seen?: (upload: WorkUpload) => void }
  ): Promise<WorkUpload | null> {
    return poll(
      () =>
        firstValueFrom(
          this.http.get<WorkUpload>(
            `${this.url(workspace)}/${encodeURIComponent(id)}`,
            inlineErrors()
          )
        ),
      (upload) => {
        seen?.(upload);
        return upload.status === 'Ready' || upload.status === 'Failed';
      },
      { deadlineMs: 10 * 60 * 1000, active }
    );
  }
}
