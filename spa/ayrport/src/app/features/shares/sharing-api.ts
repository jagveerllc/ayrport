import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import type {
  AcceptedShare,
  CreatedShareInvitation,
  PersonShare,
  ReceivedShareInvitation,
  SharedTitle,
  ShareInvitation,
} from '@/api/types';

/**
 * People shares and invitations to play a game, for the game's editors and for recipients. The pages show
 * why a list or an invitation failed; answering an invitation leaves that to the shared error toast.
 */
@Injectable({ providedIn: 'root' })
export class SharingApi {
  private readonly http = inject(HttpClient);
  private readonly received = `/api/share-invitations`;

  shares(base: string): Observable<PersonShare[]> {
    return this.http.get<PersonShare[]>(`${base}/people`, inlineErrors());
  }

  revoke(base: string, shareId: string): Observable<void> {
    return this.http.delete<void>(`${base}/people/${encodeURIComponent(shareId)}`, inlineErrors());
  }

  invitations(base: string): Observable<ShareInvitation[]> {
    return this.http.get<ShareInvitation[]>(`${base}/people/invitations`, inlineErrors());
  }

  /** An invitation link for an email address, the same whether or not it has an account. */
  invite(
    base: string,
    email: string,
    expiresAt: string | null
  ): Observable<CreatedShareInvitation> {
    return this.http.post<CreatedShareInvitation>(
      `${base}/people/invitations`,
      { email, expiresAt },
      inlineErrors()
    );
  }

  withdraw(base: string, invitationId: string): Observable<void> {
    return this.http.delete<void>(
      `${base}/people/invitations/${encodeURIComponent(invitationId)}`,
      inlineErrors()
    );
  }

  /** An expired invitation's link works for seven more days. */
  renew(base: string, invitationId: string): Observable<ShareInvitation> {
    return this.http.post<ShareInvitation>(
      `${base}/people/invitations/${encodeURIComponent(invitationId)}/renew`,
      null,
      inlineErrors()
    );
  }

  mine(): Observable<ReceivedShareInvitation[]> {
    return this.http.get<ReceivedShareInvitation[]>(this.received, inlineErrors());
  }

  /** The titles the person can open because someone shared them. */
  sharedWithMe(): Observable<SharedTitle[]> {
    return this.http.get<SharedTitle[]>('/api/me/shares', inlineErrors());
  }

  accept(invitationId: string, token: string | null): Observable<AcceptedShare> {
    return this.http.post<AcceptedShare>(
      `${this.received}/${encodeURIComponent(invitationId)}/accept`,
      { token }
    );
  }

  decline(invitationId: string, token: string | null): Observable<void> {
    return this.http.post<void>(`${this.received}/${encodeURIComponent(invitationId)}/decline`, {
      token,
    });
  }

  /** Asks whoever shared the title for a new invitation, in place of an expired one. */
  ask(invitationId: string): Observable<void> {
    return this.http.post<void>(`${this.received}/${encodeURIComponent(invitationId)}/ask`, null);
  }
}
