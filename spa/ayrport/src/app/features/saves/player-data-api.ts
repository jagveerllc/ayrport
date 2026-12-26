import { HttpClient, HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { AUTOSAVE, forgetAutosaves } from '@/core/autosave-store';
import { Observable, firstValueFrom, tap } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { DeletedData, MySave } from '@/api/types';

/** One saved slot as `GET /api/me/saves/{gameId}/{slot}` answers it. */
export interface SavedSlot {
  data: unknown;
  revision: string;
  updatedAt: string;
}

const autosaveUrl = (gameId: string) =>
  `/api/games/${encodeURIComponent(gameId)}/saves/${AUTOSAVE}`;

/**
 * The signed-in person's own data: their saves across games, and deleting everything Ayrport keeps
 * about them. Saves stay readable, exportable and deletable whatever happened to their games.
 */
@Injectable({ providedIn: 'root' })
export class PlayerDataApi {
  private readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly saves = `/api/me/saves`;

  list(): Observable<MySave[]> {
    return this.http.get<MySave[]>(this.saves, inlineErrors());
  }

  /** Every save, or one game's, as the JSON file the API streams. */
  export(gameId?: string): Observable<Blob> {
    return this.http.get(`${this.saves}/export`, {
      ...inlineErrors(),
      responseType: 'blob',
      ...(gameId ? { params: { gameId } } : {}),
    });
  }

  /** The person's autosave of a title they can open; null when there is none. */
  async autosave(gameId: string): Promise<SavedSlot | null> {
    try {
      return await firstValueFrom(this.http.get<SavedSlot>(autosaveUrl(gameId), inlineErrors()));
    } catch (error) {
      if (
        error instanceof HttpErrorResponse &&
        error.status === 404 &&
        error.error?.code === 'save-not-found'
      )
        return null;
      throw error;
    }
  }

  /** Makes `data` the autosave, only while `existing` is still the one the person saw. A refusal shows as a toast. */
  replaceAutosave(gameId: string, data: unknown, existing: SavedSlot | null): Observable<unknown> {
    return this.http.put(
      autosaveUrl(gameId),
      { data },
      { headers: existing ? { 'If-Match': existing.revision } : { 'If-None-Match': '*' } }
    );
  }

  deleteAutosave(gameId: string, revision: string): Observable<void> {
    return this.http
      .delete<void>(autosaveUrl(gameId), { ...inlineErrors(), headers: { 'If-Match': revision } })
      .pipe(this.clearPending(gameId));
  }

  /** One slot's data. */
  read(save: MySave): Observable<SavedSlot> {
    return this.http.get<SavedSlot>(
      `${this.saves}/${encodeURIComponent(save.gameId)}/${encodeURIComponent(save.slot)}`,
      inlineErrors()
    );
  }

  /** Capture the owner before the deletion. A later sign-in must never affect someone else's writes. */
  private clearPending<T>(gameId?: string) {
    const subject = this.auth.userId();
    return tap<T>(() => void forgetAutosaves(subject, gameId));
  }

  /** One slot, only while it is still the revision the person saw (412 `save-conflict` otherwise). */
  deleteSlot(save: MySave): Observable<void> {
    const deletion = this.http.delete<void>(
      `${this.saves}/${encodeURIComponent(save.gameId)}/${encodeURIComponent(save.slot)}`,
      { ...inlineErrors(), headers: new HttpHeaders({ 'If-Match': save.revision }) }
    );
    return save.slot === AUTOSAVE ? deletion.pipe(this.clearPending(save.gameId)) : deletion;
  }

  /** Every slot of one game. */
  deleteGame(gameId: string): Observable<void> {
    return this.http
      .delete<void>(`${this.saves}/${encodeURIComponent(gameId)}`, inlineErrors())
      .pipe(this.clearPending(gameId));
  }

  /** Every slot of every game. */
  deleteAll(): Observable<void> {
    return this.http.delete<void>(this.saves, inlineErrors()).pipe(this.clearPending());
  }

  /** Deletes everything Ayrport keeps about the person; `confirm` is their email address (or subject). */
  deleteMyData(confirm: string): Observable<DeletedData> {
    return this.http
      .post<DeletedData>(`/api/me/data/delete`, { confirm }, inlineErrors())
      .pipe(this.clearPending());
  }
}
