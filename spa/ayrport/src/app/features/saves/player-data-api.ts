import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { forgetUnsent } from '@/core/work/unsent-saves';
import { Observable, tap } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { DeletedData, MySave } from '@/api/types';

/** One saved slot as `GET /api/me/saves/{workId}/{slot}` answers it. */
export interface SavedSlot {
  data: unknown;
  revision: number;
  updatedAt: string;
}

/**
 * The signed-in person's own data: their saves across works, and deleting everything Ayrport keeps
 * about them. Saves stay readable, exportable and deletable whatever happened to their works.
 */
@Injectable({ providedIn: 'root' })
export class PlayerDataApi {
  private readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly saves = `/api/me/saves`;

  list(): Observable<MySave[]> {
    return this.http.get<MySave[]>(this.saves, inlineErrors());
  }

  /** Every save, or one work's, as the JSON file the API streams. */
  export(workId?: string): Observable<Blob> {
    return this.http.get(`${this.saves}/export`, {
      ...inlineErrors(),
      responseType: 'blob',
      ...(workId ? { params: { workId } } : {}),
    });
  }

  /** One slot's data. */
  read(save: MySave): Observable<SavedSlot> {
    return this.http.get<SavedSlot>(
      `${this.saves}/${encodeURIComponent(save.workId)}/${encodeURIComponent(save.slot)}`,
      inlineErrors()
    );
  }

  /** Capture the owner before the deletion. A later sign-in must never affect someone else's writes. */
  private clearPending<T>(workId?: string) {
    const subject = this.auth.userId();
    return tap<T>(() => void forgetUnsent(subject, workId));
  }

  /** One slot, only while it is still the revision the person saw. */
  deleteSlot({ workId, slot, revision }: MySave): Observable<void> {
    return this.http
      .delete<void>(`${this.saves}/${encodeURIComponent(workId)}/${encodeURIComponent(slot)}`, {
        ...inlineErrors(),
        params: { revision },
      })
      .pipe(this.clearPending(workId));
  }

  /** Every slot of one work. */
  deleteWork(workId: string): Observable<void> {
    return this.http
      .delete<void>(`${this.saves}/${encodeURIComponent(workId)}`, inlineErrors())
      .pipe(this.clearPending(workId));
  }

  /** Every slot of every work. */
  deleteAll(): Observable<void> {
    return this.http.delete<void>(this.saves, inlineErrors()).pipe(this.clearPending());
  }

  /** Takes back every yes to a title that may show the person's name. */
  takeNamesBack(): Observable<void> {
    return this.http.delete<void>('/api/me/names', inlineErrors());
  }

  /** Deletes everything Ayrport keeps about the person; `confirm` is their email address (or subject). */
  deleteMyData(confirm: string): Observable<DeletedData> {
    return this.http
      .post<DeletedData>(`/api/me/data/delete`, { confirm }, inlineErrors())
      .pipe(this.clearPending());
  }
}
